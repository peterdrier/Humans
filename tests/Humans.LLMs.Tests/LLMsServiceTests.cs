using Humans.Users.Contracts;
using Humans.Base.Authorization;
using Humans.Auth.Contracts;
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
    private static readonly string OpusNow = LLMModelCatalog.FindCurrent("opus")!.Id;
    private static readonly LLMModelRow SonnetNow = LLMModelCatalog.FindCurrent(LLMsService.FallbackFamily)!;
    private static readonly LLMRequest Request = new("Agent", "claude-test", "System", [], [], 100);

    private readonly ILLMsRepository _repo = Substitute.For<ILLMsRepository>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private LLMCall? _logged;

    public LLMsServiceTests()
    {
        _repo.AddAsync(Arg.Do<LLMCall>(c => _logged = c), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _caller.AsUser(_adminId);
        _roles.IsUserAdminAsync(_adminId, Arg.Any<CancellationToken>()).Returns(true);
    }

    private LLMsService CreateService(params LLMStreamEvent[] events) => CreateService(null, events);

    private LLMsService CreateService(Action<LLMRequest>? onRequest, params LLMStreamEvent[] events) => new(
        new ScriptedClient(events, onRequest), _repo, Options.Create(new AnthropicOptions { ApiKey = "key" }),
        new FakeClock(Now), FixedOrgTimeZone.Madrid, _settings, _audit,
        _caller, Substitute.For<IUserService>(), _roles, NullLogger<LLMsService>.Instance);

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
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>()).Returns("opus");
        var service = CreateService(
            new LLMStreamEvent(null, null, null, Usage: new LLMUsage(100, 1, 0, 0, null)),
            Final("end_turn"));
        var events = new List<LLMStreamEvent>();

        await foreach (var evt in service.StreamAsync(Request with { Model = null }))
            events.Add(evt);

        events[0].Usage!.Model.Should().Be(OpusNow);
        events[1].Final!.Model.Should().Be(OpusNow);
        _logged!.Model.Should().Be(OpusNow);
    }

    [HumansFact]
    public async Task CountTokensAsync_DefaultRequested_UsesConfiguredModel()
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>()).Returns("opus");
        var client = Substitute.For<IAnthropicClient>();
        client.CountTokensAsync(OpusNow, "System", Arg.Any<CancellationToken>()).Returns(42);
        var service = new LLMsService(client, _repo, Options.Create(new AnthropicOptions()),
            new FakeClock(Now), FixedOrgTimeZone.Madrid, _settings, Substitute.For<IAuditLogService>(),
            _caller, Substitute.For<IUserService>(), _roles, NullLogger<LLMsService>.Instance);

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
    [Xunit.InlineData("opus", "opus")]
    [Xunit.InlineData("claude-opus-4-8", "opus")]
    [Xunit.InlineData("claude-retired", LLMsService.FallbackFamily)]
    [Xunit.InlineData(null, LLMsService.FallbackFamily)]
    public async Task StreamAsync_NoModel_UsesDefaultFamilyCurrentModel(string? setting, string expectedFamily)
    {
        _settings.GetValueAsync(SettingKeys.LLMsDefaultModel, Arg.Any<CancellationToken>()).Returns(setting);

        await foreach (var _ in CreateService(Final("end_turn"))
                           .StreamAsync(Request with { Model = null }, Xunit.TestContext.Current.CancellationToken))
        {
        }

        _logged!.Model.Should().Be(LLMModelCatalog.FindCurrent(expectedFamily)!.Id);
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
    [Xunit.InlineData(null, null, "sonnet", "high", null)]
    [Xunit.InlineData("opus", "max", "opus", "max", null)]
    [Xunit.InlineData("claude-sonnet-4-6", "xhigh", "sonnet", "xhigh", null)]
    [Xunit.InlineData("claude-opus-4-8", "low", "opus", "low", null)]
    [Xunit.InlineData("claude-retired", "high", "sonnet", "high", "claude-retired at high effort")]
    [Xunit.InlineData("claude-retired", null, "sonnet", "high", "claude-retired")]
    [Xunit.InlineData("opus", "extreme", "sonnet", "high", "opus at extreme effort")]
    public async Task GetDefault_StoredChoice_ResolvesToFamilyCurrentModel(
        string? stored, string? effort, string expectedFamily, string expectedEffort, string? expectedUnusable)
    {
        StoreDefault(stored, effort);

        var current = await CreateService().GetDefaultAsync(Xunit.TestContext.Current.CancellationToken);

        var model = LLMModelCatalog.FindCurrent(expectedFamily)!;
        current.Should().Be(new LLMsDefault(expectedFamily, expectedEffort, model.Id, expectedEffort, expectedUnusable));
        current.Clamped.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetDefault_NoStoredEffort_TakesCurrentModelsDefault()
    {
        StoreDefault("opus", null);

        var current = await CreateService().GetDefaultAsync(Xunit.TestContext.Current.CancellationToken);

        current.Effort.Should().Be(LLMModelCatalog.FindCurrent("opus")!.DefaultEffort);
    }

    [HumansFact]
    public async Task StreamAsync_NoModel_SendsDefaultPair()
    {
        StoreDefault("opus", "xhigh");

        var sent = await SentAsync(Request with { Model = null });

        (sent.Model, sent.Effort).Should().Be((OpusNow, "xhigh"));
    }

    [HumansFact]
    public async Task StreamAsync_NoModelRetiredDefault_SendsFallbackPair()
    {
        StoreDefault("claude-retired", "xhigh");

        var sent = await SentAsync(Request with { Model = null });

        (sent.Model, sent.Effort).Should().Be((SonnetNow.Id, SonnetNow.DefaultEffort));
    }

    [HumansFact]
    public async Task StreamAsync_DefaultModelNamedWithoutEffort_SendsDefaultEffort()
    {
        StoreDefault("opus", "xhigh");

        var sent = await SentAsync(Request with { Model = OpusNow });

        sent.Effort.Should().Be("xhigh");
    }

    [HumansFact]
    public async Task StreamAsync_OtherModelWithoutEffort_SendsNone()
    {
        StoreDefault("opus", "xhigh");

        var sent = await SentAsync(Request with { Model = SonnetNow.Id });

        sent.Effort.Should().BeNull();
    }

    [HumansFact]
    public async Task StreamAsync_ExplicitEffort_IsSentUnchanged()
    {
        StoreDefault("opus", "xhigh");

        var sent = await SentAsync(Request with { Model = SonnetNow.Id, Effort = "low" });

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
        var saved = await CreateService().SetDefaultAsync("opus", "xhigh", Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeTrue();
        await _settings.Received().SetValueAsync(SettingKeys.LLMsDefaultModel, "opus", Arg.Any<CancellationToken>());
        await _settings.Received().SetValueAsync(SettingKeys.LLMsDefaultEffort, "xhigh", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SetDefault_ValidPair_AuditsTheChange()
    {
        StoreDefault("sonnet", "high");
        await CreateService().SetDefaultAsync("opus", "xhigh", Xunit.TestContext.Current.CancellationToken);

        await _audit.Received().LogAsync(LLMsAuditActions.LLMsDefaultModelChanged, Arg.Any<string>(), Guid.Empty,
            "Default model changed from sonnet at high effort to opus at xhigh effort", _adminId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [Xunit.InlineData("opus", "extreme")]
    [Xunit.InlineData("claude-retired", "high")]
    [Xunit.InlineData("claude-opus-5-5", "high")]
    [Xunit.InlineData("opus", "")]
    public async Task SetDefault_PairNotInCatalog_SavesNothing(string family, string effort)
    {
        var saved = await CreateService().SetDefaultAsync(family, effort, Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeFalse();
        await _settings.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!, default);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, "", Guid.Empty, "", Guid.Empty);
    }

    [HumansFact]
    public async Task SetDefault_SameAsCurrent_WritesNothing()
    {
        StoreDefault("opus", "xhigh");

        var saved = await CreateService().SetDefaultAsync("opus", "xhigh", Xunit.TestContext.Current.CancellationToken);

        saved.Should().BeTrue();
        await _settings.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!, default);
    }

    [HumansFact]
    public async Task SetDefault_NonAdmin_IsDenied()
    {
        _caller.AsUser(Guid.NewGuid());

        await FluentActions.Awaiting(() => CreateService().SetDefaultAsync("opus", "xhigh"))
            .Should().ThrowAsync<AccessDeniedException>();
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
