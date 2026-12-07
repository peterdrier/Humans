using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Humans.LLMs.Contracts;
using Humans.LLMs.Data;
using Humans.LLMs.Domain;
using Humans.LLMs.Models;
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
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private LLMCall? _logged;

    public LLMsServiceTests() =>
        _repo.AddAsync(Arg.Do<LLMCall>(c => _logged = c), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

    private LLMsService CreateService(params LLMStreamEvent[] events) => CreateService(null, events);

    private LLMsService CreateService(Action<LLMRequest>? onRequest, params LLMStreamEvent[] events) => new(
        new ScriptedClient(events, onRequest), _repo, Options.Create(new AnthropicOptions { ApiKey = "key" }),
        new FakeClock(Now), FixedOrgTimeZone.Madrid, _settings, _audit,
        NullLogger<LLMsService>.Instance);

    private void StoreDefault(string? model, string? effort)
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>()).Returns(model);
        _settings.GetValueAsync(SettingKeys.LLMsDefaultEffort, Arg.Any<CancellationToken>()).Returns(effort);
    }

    private async Task<LLMRequest> SentAsync(LLMRequest request)
    {
        LLMRequest? sent = null;
        await foreach (var _ in CreateService(r => sent = r, Final("end_turn")).StreamAsync(request, Xunit.TestContext.Current.CancellationToken))
        {
        }

        return sent!;
    }

    private static LLMStreamEvent Final(string stopReason, LLMFailure? failure = null) =>
        new(null, null, new LLMUsage(100, 20, 5, 3, stopReason), Failure: failure);

    [HumansFact]
    public async Task StreamAsync_DefaultRequested_ReportsResolvedModel()
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>())
            .Returns("claude-opus-5-5");
        var service = CreateService(
            new LLMStreamEvent(null, null, null, Usage: new LLMUsage(100, 1, 0, 0, null)),
            Final("end_turn"));
        var events = new List<LLMStreamEvent>();

        await foreach (var evt in service.StreamAsync(Request with { Model = null }))
            events.Add(evt);

        events[0].Usage!.Model.Should().Be("claude-opus-5-5");
        events[1].Final!.Model.Should().Be("claude-opus-5-5");
        _logged!.Model.Should().Be("claude-opus-5-5");
    }

    [HumansFact]
    public async Task CountTokensAsync_DefaultRequested_UsesConfiguredModel()
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>())
            .Returns("claude-opus-5-5");
        var client = Substitute.For<IAnthropicClient>();
        client.CountTokensAsync("claude-opus-5-5", "System", Arg.Any<CancellationToken>()).Returns(42);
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
    [Xunit.InlineData("claude-opus-5-5", "claude-opus-5-5")]
    [Xunit.InlineData("claude-retired", LLMsService.FallbackModel)]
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

    [HumansTheory]
    [Xunit.InlineData(null, null, LLMsService.FallbackModel, "high", null)]
    [Xunit.InlineData("claude-opus-5-5", null, "claude-opus-5-5", "medium", null)]
    [Xunit.InlineData("claude-opus-5-5", "max", "claude-opus-5-5", "max", null)]
    [Xunit.InlineData("claude-retired", "high", LLMsService.FallbackModel, "high", "claude-retired at high effort")]
    [Xunit.InlineData("claude-retired", null, LLMsService.FallbackModel, "high", "claude-retired")]
    [Xunit.InlineData("claude-opus-4-6", "xhigh", LLMsService.FallbackModel, "high", "claude-opus-4-6 at xhigh effort")]
    public async Task GetDefault_StoredChoice_ResolvesOrFallsBack(
        string? model, string? effort, string expectedModel, string expectedEffort, string? expectedUnusable)
    {
        StoreDefault(model, effort);

        var current = await CreateService().GetDefaultAsync(Xunit.TestContext.Current.CancellationToken);

        current.Should().Be(new LLMsDefault(expectedModel, expectedEffort, expectedUnusable));
    }

    [HumansFact]
    public async Task StreamAsync_NoModel_SendsDefaultPair()
    {
        StoreDefault("claude-opus-5-5", "xhigh");

        var sent = await SentAsync(Request with { Model = null });

        (sent.Model, sent.Effort).Should().Be(("claude-opus-5-5", "xhigh"));
    }

    [HumansFact]
    public async Task StreamAsync_NoModelRetiredDefault_SendsFallbackPair()
    {
        StoreDefault("claude-retired", "high");

        var sent = await SentAsync(Request with { Model = null });

        (sent.Model, sent.Effort).Should().Be((LLMsService.FallbackModel, "high"));
    }

    [HumansFact]
    public async Task StreamAsync_DefaultModelNamedWithoutEffort_SendsDefaultEffort()
    {
        StoreDefault("claude-opus-5-5", "xhigh");

        var sent = await SentAsync(Request with { Model = "claude-opus-5-5" });

        sent.Effort.Should().Be("xhigh");
    }

    [HumansFact]
    public async Task StreamAsync_OtherModelWithoutEffort_SendsNone()
    {
        StoreDefault("claude-opus-5-5", "xhigh");

        var sent = await SentAsync(Request with { Model = "claude-sonnet-5-5" });

        sent.Effort.Should().BeNull();
    }

    [HumansFact]
    public async Task StreamAsync_ExplicitEffort_IsSentUnchanged()
    {
        StoreDefault("claude-opus-5-5", "xhigh");

        var sent = await SentAsync(Request with { Model = "claude-sonnet-5-5", Effort = "low" });

        sent.Effort.Should().Be("low");
    }

    [HumansTheory]
    [Xunit.InlineData("claude-opus-4-6", "xhigh")]
    [Xunit.InlineData("claude-haiku-4-5", "high")]
    [Xunit.InlineData("claude-unknown", "high")]
    public async Task StreamAsync_EffortTheModelRejects_IsNotSent(string model, string effort)
    {
        var sent = await SentAsync(Request with { Model = model, Effort = effort });

        sent.Effort.Should().BeNull();
    }

    [HumansFact]
    public async Task SetDefault_ValidPair_SavesBothSettings()
    {
        var saved = await CreateService().SetDefaultAsync("claude-opus-5-5", "xhigh", Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeTrue();
        await _settings.Received().SetValueAsync(SettingKeys.LLMsDefaultModel, "claude-opus-5-5", Arg.Any<CancellationToken>());
        await _settings.Received().SetValueAsync(SettingKeys.LLMsDefaultEffort, "xhigh", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SetDefault_ValidPair_AuditsEffort()
    {
        StoreDefault("claude-sonnet-5-5", "high");
        var actor = Guid.NewGuid();

        await CreateService().SetDefaultAsync("claude-opus-5-5", "xhigh", actor, Xunit.TestContext.Current.CancellationToken);

        await _audit.Received().LogAsync(LLMsAuditActions.LLMsDefaultModelChanged, Arg.Any<string>(), Guid.Empty,
            "Default model changed from claude-sonnet-5-5 at high effort to claude-opus-5-5 at xhigh effort", actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [Xunit.InlineData("claude-opus-4-6", "xhigh")]
    [Xunit.InlineData("claude-retired", "high")]
    [Xunit.InlineData("claude-opus-5-5", "")]
    [Xunit.InlineData("claude-haiku-4-5", "high")]
    public async Task SetDefault_PairNotInCatalog_SavesNothing(string model, string effort)
    {
        var saved = await CreateService().SetDefaultAsync(model, effort, Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeFalse();
        await _settings.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!, default);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, "", Guid.Empty, "", Guid.Empty);
    }

    [HumansFact]
    public async Task SetDefault_SameAsCurrent_WritesNothing()
    {
        StoreDefault("claude-opus-5-5", "xhigh");

        var saved = await CreateService().SetDefaultAsync("claude-opus-5-5", "xhigh", Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeTrue();
        await _settings.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!, default);
    }

    private sealed class ScriptedClient(IReadOnlyList<LLMStreamEvent> events, Action<LLMRequest>? onRequest = null) : IAnthropicClient
    {
        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            onRequest?.Invoke(request);
            foreach (var evt in events)
            {
                await Task.Yield();
                yield return evt;
            }
        }

        public Task<int> CountTokensAsync(string model, string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
