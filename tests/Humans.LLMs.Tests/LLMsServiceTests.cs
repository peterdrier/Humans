using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Humans.LLMs.Contracts;
using Humans.LLMs.Data;
using Humans.LLMs.Domain;
using Humans.LLMs.Services;
using Humans.Audit.Contracts;
using Humans.LLMs.Services.Anthropic;
using Humans.Settings.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.LLMs.Tests;

public sealed class LLMsServiceTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 4, 12, 0);
    private static readonly LLMRequest Request = new("Agent", "claude-test", "System", [], [], 100);

    private readonly ILLMsRepository _repo = Substitute.For<ILLMsRepository>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private LLMCall? _logged;

    public LLMsServiceTests() =>
        _repo.AddAsync(Arg.Do<LLMCall>(c => _logged = c), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

    private LLMsService CreateService(params LLMStreamEvent[] events) => new(
        new ScriptedClient(events), _repo, Options.Create(new AnthropicOptions { ApiKey = "key" }),
        new FakeClock(Now), FixedOrgTimeZone.Madrid, _settings, Substitute.For<IAuditLogService>(),
        NullLogger<LLMsService>.Instance);

    private static LLMStreamEvent Final(string stopReason, LLMFailure? failure = null) =>
        new(null, null, new LLMUsage(100, 20, 5, 3, stopReason), Failure: failure);

    [HumansFact]
    public async Task StreamAsync_DefaultRequested_ReportsResolvedModel()
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>())
            .Returns("claude-configured");
        var service = CreateService(
            new LLMStreamEvent(null, null, null, Usage: new LLMUsage(100, 1, 0, 0, null)),
            Final("end_turn"));
        var events = new List<LLMStreamEvent>();

        await foreach (var evt in service.StreamAsync(Request with { Model = null }))
            events.Add(evt);

        events[0].Usage!.Model.Should().Be("claude-configured");
        events[1].Final!.Model.Should().Be("claude-configured");
        _logged!.Model.Should().Be("claude-configured");
    }

    [HumansFact]
    public async Task CountTokensAsync_DefaultRequested_UsesConfiguredModel()
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>())
            .Returns("claude-configured");
        var client = Substitute.For<IAnthropicClient>();
        client.CountTokensAsync("claude-configured", "System", Arg.Any<CancellationToken>()).Returns(42);
        var service = new LLMsService(client, _repo, Options.Create(new AnthropicOptions()),
            new FakeClock(Now), FixedOrgTimeZone.Madrid, _settings, Substitute.For<IAuditLogService>(),
            NullLogger<LLMsService>.Instance);

        (await service.CountTokensAsync(null, "System")).Should().Be(42);
    }

    [HumansTheory]
    [Xunit.InlineData("end_turn", false, false, nameof(LLMCallOutcome.Succeeded))]
    [Xunit.InlineData("refusal", false, false, nameof(LLMCallOutcome.Refused))]
    [Xunit.InlineData("error", true, false, nameof(LLMCallOutcome.Failed))]
    [Xunit.InlineData("error", true, true, nameof(LLMCallOutcome.OutOfCredit))]
    public async Task StreamAsync_FinalEvent_LogsOutcome(
        string stopReason, bool failed, bool outOfCredit, string expected)
    {
        var failure = failed ? new LLMFailure(outOfCredit, outOfCredit ? "billing_error" : "overloaded_error") : null;
        var service = CreateService(new LLMStreamEvent("Hi", null, null), Final(stopReason, failure));

        await foreach (var _ in service.StreamAsync(Request, Xunit.TestContext.Current.CancellationToken))
        {
        }

        _logged!.Outcome.Should().Be(Enum.Parse<LLMCallOutcome>(expected));
        _logged.Caller.Should().Be("Agent");
        _logged.Model.Should().Be("claude-test");
        (_logged.InputTokens, _logged.OutputTokens, _logged.CacheReadTokens, _logged.CacheCreationTokens)
            .Should().Be((100, 20, 5, 3));
        _logged.Error.Should().Be(failure?.Reason);
    }

    [HumansFact]
    public async Task StreamAsync_CallerStopsEarly_LogsInterruptedWithKnownUsage()
    {
        var service = CreateService(
            new LLMStreamEvent(null, null, null, Usage: new LLMUsage(100, 1, 0, 0, null)),
            new LLMStreamEvent("Hi", null, null),
            Final("end_turn"));

        await foreach (var evt in service.StreamAsync(Request, Xunit.TestContext.Current.CancellationToken))
        {
            if (evt.TextDelta is not null)
                break;
        }

        _logged!.Outcome.Should().Be(LLMCallOutcome.Interrupted);
        _logged.InputTokens.Should().Be(100);
    }

    [HumansTheory]
    [Xunit.InlineData("claude-picked", "claude-picked")]
    [Xunit.InlineData(null, LLMsService.FallbackModel)]
    public async Task StreamAsync_NoModel_UsesDefaultModel(string? setting, string expected)
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>()).Returns(setting);

        await foreach (var _ in CreateService(Final("end_turn"))
                           .StreamAsync(Request with { Model = null }, Xunit.TestContext.Current.CancellationToken))
        {
        }

        _logged!.Model.Should().Be(expected);
    }

    [HumansTheory]
    [Xunit.InlineData(nameof(LLMCallOutcome.OutOfCredit), true)]
    [Xunit.InlineData(nameof(LLMCallOutcome.Succeeded), false)]
    public async Task IsOutOfCredit_FollowsLatestAnsweredCall(string latest, bool expected)
    {
        _repo.GetLatestAsync(
                Arg.Is<IReadOnlyCollection<LLMCallOutcome>>(o => !o.Contains(LLMCallOutcome.Interrupted) && !o.Contains(LLMCallOutcome.Failed)),
                Arg.Any<CancellationToken>())
            .Returns(new LLMCall { Outcome = Enum.Parse<LLMCallOutcome>(latest) });

        (await CreateService().IsOutOfCreditAsync(Xunit.TestContext.Current.CancellationToken)).Should().Be(expected);
    }

    [HumansFact]
    public async Task GetDashboard_SameCallerModel_SharesOneRow()
    {
        _repo.GetSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>()).Returns([
            new LLMCall { Caller = "Agent", Model = "a", StartedAt = Now - Duration.FromHours(1), InputTokens = 10, CacheCreationTokens = 5, OutputTokens = 2 },
            new LLMCall { Caller = "Agent", Model = "a", StartedAt = Now - Duration.FromDays(3), InputTokens = 10, Outcome = LLMCallOutcome.Failed },
            new LLMCall { Caller = "Surveys", Model = "b", StartedAt = Now - Duration.FromDays(2), OutputTokens = 7 },
        ]);

        var dashboard = await CreateService().GetDashboardAsync(Xunit.TestContext.Current.CancellationToken);

        var agent = dashboard.Callers.Single(c => string.Equals(c.Caller, "Agent", StringComparison.Ordinal));
        (agent.Calls, agent.CallsToday, agent.InputTokens, agent.Problems).Should().Be((2, 1, 25L, 1));
        dashboard.Callers.Should().HaveCount(2);
        dashboard.Problems.Should().ContainSingle();
        dashboard.Days.Should().HaveCount(3);
    }

    private sealed class ScriptedClient(IReadOnlyList<LLMStreamEvent> events) : IAnthropicClient
    {
        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var evt in events)
            {
                await Task.Yield();
                yield return evt;
            }
        }

        public Task<int> CountTokensAsync(string model, string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyList<LLMModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LLMModelInfo>>([]);
    }
}
