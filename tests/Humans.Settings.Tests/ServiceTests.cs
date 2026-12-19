using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Settings.Contracts;
using Humans.Settings.Data;
using Humans.Settings.Domain;
using Humans.Settings.Services;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NodaTime;
using NSubstitute;

namespace Humans.Settings.Tests;

/// <summary>
/// The section boundary: <see cref="Service"/> maps the internal
/// <see cref="EventSettings"/> entity to <see cref="EventSettingsInfo"/> on the
/// way out and back on the way in.
/// </summary>
public sealed class ServiceTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 8, 21, 10, 0);
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly ISettingsRepository _repository = Substitute.For<ISettingsRepository>();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly IEventSettingsChangeListener _listenerOne = Substitute.For<IEventSettingsChangeListener>();
    private readonly IEventSettingsChangeListener _listenerTwo = Substitute.For<IEventSettingsChangeListener>();
    private readonly IClock _clock = Substitute.For<IClock>();
    private readonly FakeCurrentUserContext _caller = new FakeCurrentUserContext().AsUser(Actor);
    private readonly IUserService _users = Substitute.For<IUserService>();

    public ServiceTests()
    {
        _clock.GetCurrentInstant().Returns(Now);
        _users.GetUserInfoAsync(Actor, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(Actor));
        _repository.GetValueAsync(SettingKeys.EventTimeZoneId, Arg.Any<CancellationToken>()).Returns((string?)null);

        var services = new ServiceCollection();
        services.AddKeyedScoped<ISettingsWriteService>(CachingSettingsService.InnerServiceKey, (_, _) => BuildSut());
        _cache = new CachingSettingsService(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CachingSettingsService>.Instance);
    }

    private readonly CachingSettingsService _cache;

    private Service BuildSut() => new(_repository, _auditLog, [_listenerOne, _listenerTwo], _cache, _clock, _caller, _users,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);

    [HumansFact]
    public async Task TimeZoneSave_WithNoEvents_StillClearsTheSnapshot()
    {
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([]);
        (await _cache.GetTimeZoneIdAsync()).Should().Be("Europe/Madrid");

        _repository.GetValueAsync(SettingKeys.EventTimeZoneId, Arg.Any<CancellationToken>()).Returns("Atlantic/Canary");
        await _cache.SaveTimeZoneAsync("Atlantic/Canary");

        (await _cache.GetTimeZoneIdAsync()).Should().Be("Atlantic/Canary");
    }

    [HumansFact]
    public async Task Writes_SystemCaller_AreDenied()
    {
        _caller.AsSystem("test");

        await FluentActions.Awaiting(() => BuildSut().SaveRetentionDaysAsync(90))
            .Should().ThrowAsync<AccessDeniedException>();
        await _repository.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!, default);
    }

    [HumansFact]
    public async Task SaveRetentionDaysAsync_ZeroDays_Refused()
    {
        var result = await BuildSut().SaveRetentionDaysAsync(0);

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceive().SetValueAsync(RetentionPeriod.Key, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveRetentionDaysAsync_Saved_AuditsPreviousPeriod()
    {
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await BuildSut().SaveRetentionDaysAsync(90);

        result.Succeeded.Should().BeTrue();
        await _repository.Received(1).SetValueAsync(RetentionPeriod.Key, "90", Arg.Any<CancellationToken>());
        await _auditLog.Received(1).LogAsync(SettingsAuditActions.RetentionPeriodChanged, SettingsAuditSubjectTypes.RetentionPeriod,
            Guid.Empty, "Retention period changed from 365 to 90 days.", Actor);
    }

    [HumansFact]
    public async Task EventReads_NoWrite_ComeFromMemory()
    {
        var first = MakeEntity(Guid.NewGuid());
        var second = MakeEntity(Guid.NewGuid());
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([first]);
        await ((IHostedService)_cache).StartAsync(CancellationToken.None);

        (_cache.GetActiveEventSettings())!.Id.Should().Be(first.Id);
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([second]);
        (_cache.GetActiveEventSettings())!.Id.Should().Be(first.Id, "a read must not reach the repository");
        await _repository.Received(1).GetAllEventSettingsAsync(Arg.Any<CancellationToken>());

        await _cache.SaveTimeZoneAsync("Atlantic/Canary");

        (_cache.GetActiveEventSettings())!.Id.Should().Be(second.Id, "a write must reload the snapshot");
    }

    [HumansFact]
    public async Task ValueReads_NoWrite_ComeFromMemory()
    {
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _repository.GetAllValuesAsync(Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, string>(StringComparer.Ordinal) { [SettingKeys.IsEmailSendingPaused] = "false" });

        (await _cache.GetValueAsync(SettingKeys.IsEmailSendingPaused)).Should().Be("false");
        (await _cache.GetValueAsync(SettingKeys.IsEmailSendingPaused)).Should().Be("false");
        await _repository.Received(1).GetAllValuesAsync(Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().GetValueAsync(SettingKeys.IsEmailSendingPaused, Arg.Any<CancellationToken>());

        _repository.GetAllValuesAsync(Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, string>(StringComparer.Ordinal) { [SettingKeys.IsEmailSendingPaused] = "true" });
        await _cache.SetValueAsync(SettingKeys.IsEmailSendingPaused, "true");

        (await _cache.GetValueAsync(SettingKeys.IsEmailSendingPaused)).Should().Be("true");
    }

    private static EventSettings MakeEntity(Guid id, bool isActive = true) => new()
    {
        Id = id,
        EventName = "Nowhere 2026",
        Year = 2026,
        TimeZoneId = "Etc/UTC",
        GateOpeningDate = new LocalDate(2026, 7, 9),
        BuildStartOffset = -25,
        EventEndOffset = 6,
        StrikeEndOffset = 9,
        EarlyEntryCapacity = new Dictionary<int, int> { [-14] = 50, [-7] = 100 },
        BarriosEarlyEntryAllocation = new Dictionary<int, int> { [-7] = 20 },
        EarlyEntryClose = Instant.FromUtc(2026, 7, 4, 12, 0),
        Status = isActive ? EventSettingsStatus.Active : EventSettingsStatus.Inactive,
    };

    [HumansFact]
    public Task SaveEventSettings_LostSaveAcknowledgement_NotifiesAffectedEvents() => AssertLostAcknowledgementNotifiesAsync(
        failedSave: 1,
        (service, draft, _) => service.SaveEventSettingsAsync(draft),
        (_, next) => [next],
        async (verify, _, next) =>
            (await verify.EventSettings.FindAsync([next]))!.EventName.Should().Be("Revised"));

    [HumansFact]
    public Task SaveTimeZone_LostSaveAcknowledgement_NotifiesAffectedEvents() => AssertLostAcknowledgementNotifiesAsync(
        failedSave: 1,
        (service, _, _) => service.SaveTimeZoneAsync("Atlantic/Canary"),
        (previous, next) => [previous, next],
        async (verify, _, _) =>
            (await verify.Settings.SingleAsync()).Value.Should().Be("Atlantic/Canary"));

    [HumansFact]
    public Task ActivateEventSettings_LostSaveAcknowledgement_NotifiesAffectedEvents() => AssertLostAcknowledgementNotifiesAsync(
        failedSave: 1,
        (service, _, next) => service.ActivateEventSettingsAsync(next),
        (previous, next) => [previous, next],
        (verify, previous, next) => AssertActivationStoredAsync(verify, previous, next, EventSettingsStatus.Active));

    [HumansFact]
    public Task CreateActiveEvent_LostFirstSave_NotifiesAffectedEvents() => AssertLostAcknowledgementNotifiesAsync(
        failedSave: 1,
        (service, draft, _) => service.CreateActiveEventAsync(draft),
        (previous, _) => [previous],
        (verify, previous, next) => AssertActivationStoredAsync(verify, previous, next, EventSettingsStatus.Inactive));

    [HumansFact]
    public Task CreateActiveEvent_LostSecondSave_NotifiesAffectedEvents() => AssertLostAcknowledgementNotifiesAsync(
        failedSave: 2,
        (service, draft, _) => service.CreateActiveEventAsync(draft),
        (previous, next) => [previous, next],
        (verify, previous, next) => AssertActivationStoredAsync(verify, previous, next, EventSettingsStatus.Active));

    private static async Task AssertActivationStoredAsync(
        SettingsDbContext verify, Guid previous, Guid next, EventSettingsStatus nextStatus)
    {
        (await verify.EventSettings.FindAsync([previous]))!.Status.Should().Be(EventSettingsStatus.Inactive);
        (await verify.EventSettings.FindAsync([next]))!.Status.Should().Be(nextStatus);
    }

    private async Task AssertLostAcknowledgementNotifiesAsync(
        int failedSave,
        Func<Service, EventSettingsInfo, Guid, Task> write,
        Func<Guid, Guid, Guid[]> expectedIds,
        Func<SettingsDbContext, Guid, Guid, Task> verifyStored)
    {
        var previous = MakeEntity(Guid.NewGuid());
        var next = MakeEntity(Guid.NewGuid(), isActive: false);
        next.GateOpeningDate = new LocalDate(2027, 7, 9);
        var options = TestDbOptions.InMemory<SettingsDbContext>();
        await using (var seed = new SettingsDbContext(options))
        {
            seed.EventSettings.AddRange(previous, next);
            await seed.SaveChangesAsync();
        }
        var failure = new IOException("Persistence acknowledgement failed");
        var writeOptions = new DbContextOptionsBuilder<SettingsDbContext>(options)
            .AddInterceptors(new LostSettingsSaveAcknowledgement(failure, failedSave)).Options;
        var service = new Service(new Repository(new TestDbContextFactory<SettingsDbContext>(writeOptions)),
            _auditLog, [_listenerOne, _listenerTwo], _cache, _clock, _caller, _users,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);
        var draft = MakeDto(next.Id, EventSettingsStatus.Inactive) with
        { GateOpeningDate = next.GateOpeningDate, EventName = "Revised", };

        Func<Task> act = () => write(service, draft, next.Id);

        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        foreach (var listener in new[] { _listenerOne, _listenerTwo })
            listener.ReceivedCalls().Select(call => (Guid)call.GetArguments()[0]!)
                .Should().BeEquivalentTo(expectedIds(previous.Id, next.Id));
        await using var verify = new SettingsDbContext(options);
        await verifyStored(verify, previous.Id, next.Id);
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }

    private sealed class LostSettingsSaveAcknowledgement(IOException failure, int failedSave) : SaveChangesInterceptor
    {
        private int _saves;

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            ++_saves == failedSave ? throw failure : ValueTask.FromResult(result);
    }

    [HumansFact]
    public Task SaveEventSettings_AuditFailure_StillNotifiesAffectedEvents() => AssertAuditFailureNotifiesAsync(
        notifiesPrevious: false,
        (service, next) => service.SaveEventSettingsAsync(
            MakeDto(next.Id, EventSettingsStatus.Inactive) with { GateOpeningDate = next.GateOpeningDate }));

    [HumansFact]
    public Task SaveTimeZone_AuditFailure_StillNotifiesAffectedEvents() => AssertAuditFailureNotifiesAsync(
        notifiesPrevious: true,
        (service, _) => service.SaveTimeZoneAsync("Atlantic/Canary"));

    [HumansFact]
    public Task ActivateEventSettings_AuditFailure_StillNotifiesAffectedEvents() => AssertAuditFailureNotifiesAsync(
        notifiesPrevious: true,
        (service, next) => service.ActivateEventSettingsAsync(next.Id));

    private async Task AssertAuditFailureNotifiesAsync(bool notifiesPrevious, Func<Service, EventSettings, Task> write)
    {
        var previous = MakeEntity(Guid.NewGuid());
        var next = MakeEntity(Guid.NewGuid(), isActive: false);
        next.GateOpeningDate = new LocalDate(2027, 7, 9);
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([previous, next]);
        _repository.GetEventSettingsByIdAsync(next.Id, Arg.Any<CancellationToken>()).Returns(next);
        _repository.SetActiveEventSettingsAsync(next.Id, Now, Arg.Any<CancellationToken>()).Returns([previous, next]);
        var failure = new IOException("Audit unavailable");
        _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Actor)
            .Returns(Task.FromException(failure));
        var service = BuildSut();

        Func<Task> act = () => write(service, next);

        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        foreach (var listener in new[] { _listenerOne, _listenerTwo })
        {
            listener.Received(1).EventSettingsChanged(next.Id);
            if (notifiesPrevious)
                listener.Received(1).EventSettingsChanged(previous.Id);
        }
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_KnownId_MapsEveryField()
    {
        var id = Guid.NewGuid();
        var row = MakeEntity(id);
        _repository.GetEventSettingsByIdAsync(row.Id, Arg.Any<CancellationToken>()).Returns(row);

        var dto = await BuildSut().GetEventSettingsByIdAsync(row.Id);

        dto.Should().NotBeNull();
        dto.Id.Should().Be(id);
        dto.EventName.Should().Be("Nowhere 2026");
        dto.Year.Should().Be(2026);
        dto.TimeZoneId.Should().Be("Europe/Madrid");
        dto.GateOpeningDate.Should().Be(new LocalDate(2026, 7, 9));
        dto.BuildStartOffset.Should().Be(-25);
        dto.EventEndOffset.Should().Be(6);
        dto.StrikeEndOffset.Should().Be(9);
        dto.EarlyEntryCapacity.Should().Equal(new Dictionary<int, int> { [-14] = 50, [-7] = 100 });
        dto.BarriosEarlyEntryAllocation.Should().Equal(new Dictionary<int, int> { [-7] = 20 });
        dto.EarlyEntryClose.Should().Be(Instant.FromUtc(2026, 7, 4, 12, 0));
        dto.Status.Should().Be(EventSettingsStatus.Active);
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_CopiesTheDictionaries()
    {
        // The entity is the section's own mutable EF object; handing its
        // dictionary out by reference would let a caller edit tracked state.
        var entity = MakeEntity(Guid.NewGuid());
        _repository.GetEventSettingsByIdAsync(entity.Id, Arg.Any<CancellationToken>()).Returns(entity);

        var dto = await BuildSut().GetEventSettingsByIdAsync(entity.Id);

        dto!.EarlyEntryCapacity.Should().NotBeSameAs(entity.EarlyEntryCapacity);
        dto.BarriosEarlyEntryAllocation.Should().NotBeSameAs(entity.BarriosEarlyEntryAllocation);
    }

    [HumansFact]
    public void GetActiveEventSettings_IsOnlyServedByTheCache()
    {
        var read = () => BuildSut().GetActiveEventSettings();

        read.Should().Throw<NotSupportedException>().WithMessage("*CachingSettingsService*");
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_UnknownId_ReturnsNull()
    {
        var unknown = Guid.NewGuid();
        _repository.GetEventSettingsByIdAsync(unknown, Arg.Any<CancellationToken>())
            .Returns((EventSettings?)null);

        var dto = await BuildSut().GetEventSettingsByIdAsync(unknown);

        dto.Should().BeNull();
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_MapsAnInactiveRow()
    {
        // Historical cycles are read by id and are not active — Rota.EventSettingsId
        // points at them long after the event.
        var id = Guid.NewGuid();
        _repository.GetEventSettingsByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(MakeEntity(id, isActive: false));

        var dto = await BuildSut().GetEventSettingsByIdAsync(id);

        dto!.Id.Should().Be(id);
        dto.Status.Should().Be(EventSettingsStatus.Inactive);
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_MapsANullBarriosAllocation()
    {
        var entity = MakeEntity(Guid.NewGuid());
        entity.BarriosEarlyEntryAllocation = null;
        _repository.GetEventSettingsByIdAsync(entity.Id, Arg.Any<CancellationToken>()).Returns(entity);

        var dto = await BuildSut().GetEventSettingsByIdAsync(entity.Id);

        dto!.BarriosEarlyEntryAllocation.Should().BeNull();
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_ValidDto_RoundTripsOntoEntity()
    {
        var id = Guid.NewGuid();
        var dto = new EventSettingsInfo(
            Id: id,
            EventName: "Nowhere 2027",
            Year: 2027,
            TimeZoneId: "Etc/UTC",
            GateOpeningDate: new LocalDate(2027, 7, 8),
            BuildStartOffset: -20,
            EventEndOffset: 5,
            StrikeEndOffset: 8,
            EarlyEntryCapacity: new Dictionary<int, int> { [-12] = 40 },
            BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null,
            Status: EventSettingsStatus.Inactive);
        _repository.GetValueAsync(SettingKeys.EventTimeZoneId, Arg.Any<CancellationToken>()).Returns("Atlantic/Canary");

        await BuildSut().SaveEventSettingsAsync(dto);

        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e =>
                e.Id == id
                && e.EventName == "Nowhere 2027"
                && e.Year == 2027
                && e.TimeZoneId == "Atlantic/Canary"
                && e.GateOpeningDate == new LocalDate(2027, 7, 8)
                && e.BuildStartOffset == -20
                && e.EventEndOffset == 5
                && e.StrikeEndOffset == 8
                && e.EarlyEntryCapacity[-12] == 40
                && e.BarriosEarlyEntryAllocation == null
                && e.EarlyEntryClose == null
                && e.Status == EventSettingsStatus.Inactive),
            Now,
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_Saved_AuditsActor()
    {
        var id = Guid.NewGuid();
        var dto = new EventSettingsInfo(
            Id: id,
            EventName: "Nowhere 2027",
            Year: 2027,
            TimeZoneId: "Europe/Madrid",
            GateOpeningDate: new LocalDate(2027, 7, 8),
            BuildStartOffset: -20,
            EventEndOffset: 5,
            StrikeEndOffset: 8,
            EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null,
            Status: EventSettingsStatus.Inactive);

        await BuildSut().SaveEventSettingsAsync(dto);

        await _auditLog.Received(1).LogAsync(
            SettingsAuditActions.EventSettingsUpdated, SettingsAuditSubjectTypes.EventSettings, id,
            Arg.Is<string>(d => d.Contains("Nowhere 2027") && d.Contains("2027-07-08")),
            Actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    // At most one Active row: no DB constraint backs it, so the service is where it holds.

    private static EventSettingsInfo MakeDto(Guid id, EventSettingsStatus status, int? earlyEntryStartOffset = null) => new(
        Id: id,
        EventName: "Nowhere 2026",
        Year: 2026,
        TimeZoneId: "Europe/Madrid",
        GateOpeningDate: new LocalDate(2026, 7, 9),
        BuildStartOffset: -25,
        EventEndOffset: 6,
        StrikeEndOffset: 9,
        EarlyEntryCapacity: new Dictionary<int, int>(),
        BarriosEarlyEntryAllocation: null,
        EarlyEntryClose: null,
        Status: status,
        EarlyEntryStartOffset: earlyEntryStartOffset);

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task EventWrites_RejectCalendarOverflowBeforeChangingRows(bool seed, bool endOverflow)
    {
        var current = MakeEntity(Guid.NewGuid());
        _repository.GetActiveEventSettingsAsync().Returns(current);
        var settings = MakeDto(Guid.NewGuid(), EventSettingsStatus.Inactive) with
        {
            BuildStartOffset = endOverflow ? -25 : int.MinValue,
            StrikeEndOffset = endOverflow ? int.MaxValue : 9,
        };
        var sut = BuildSut();
        if (seed)
        {
            var act = () => sut.CreateActiveEventAsync(settings);
            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("Event dates must stay within the supported calendar range.");
        }
        else
        {
            var result = await sut.SaveEventSettingsAsync(settings);
            result.Succeeded.Should().BeFalse();
            result.ErrorMessage.Should().Be("Event dates must stay within the supported calendar range.");
        }
        _repository.ReceivedCalls().Where(c => string.Equals(c.GetMethodInfo().Name, nameof(ISettingsRepository.UpsertEventSettingsAsync), StringComparison.Ordinal))
            .Should().BeEmpty();
        current.Status.Should().Be(EventSettingsStatus.Active);
        _auditLog.ReceivedCalls().Should().BeEmpty();
        _listenerOne.ReceivedCalls().Should().BeEmpty();
        _listenerTwo.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false, -1, 9)]
    [Xunit.InlineData(true, -1, 9)]
    [Xunit.InlineData(false, 6, 5)]
    [Xunit.InlineData(true, 6, 5)]
    public async Task EventWrites_RejectInvertedWindowsBeforeChangingRows(bool seed, int eventEnd, int strikeEnd)
    {
        var current = MakeEntity(Guid.NewGuid());
        _repository.GetActiveEventSettingsAsync().Returns(current);
        var settings = MakeDto(Guid.NewGuid(), EventSettingsStatus.Inactive) with
        {
            EventEndOffset = eventEnd,
            StrikeEndOffset = strikeEnd,
        };
        var sut = BuildSut();
        var error = eventEnd < 0
            ? "Event end must be on or after gate opening."
            : "Strike end must be on or after event end.";
        if (seed)
        {
            var act = () => sut.CreateActiveEventAsync(settings);
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(error);
        }
        else
        {
            var result = await sut.SaveEventSettingsAsync(settings);
            result.Succeeded.Should().BeFalse();
            result.ErrorMessage.Should().Be(error);
        }
        _repository.ReceivedCalls().Where(c => string.Equals(c.GetMethodInfo().Name,
            nameof(ISettingsRepository.UpsertEventSettingsAsync), StringComparison.Ordinal)).Should().BeEmpty();
        current.Status.Should().Be(EventSettingsStatus.Active);
        _auditLog.ReceivedCalls().Should().BeEmpty();
        _listenerOne.ReceivedCalls().Should().BeEmpty();
        _listenerTwo.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(0, 0)]
    [Xunit.InlineData(6, 6)]
    public async Task SaveEventSettingsAsync_NoStrikeDays_IsAccepted(int eventEnd, int strikeEnd)
    {
        var settings = MakeDto(Guid.NewGuid(), EventSettingsStatus.Inactive) with
        {
            EventEndOffset = eventEnd,
            StrikeEndOffset = strikeEnd,
        };

        var result = await BuildSut().SaveEventSettingsAsync(settings);

        result.Succeeded.Should().BeTrue();
        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e => e.EventEndOffset == eventEnd && e.StrikeEndOffset == strikeEnd),
            Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    // The EarlyEntryStartOffset invariant: BuildStartOffset ≤ offset < 0.

    [HumansFact]
    public async Task SaveEventSettingsAsync_EarlyEntryBeforeBuildStart_IsRefused()
    {
        var id = Guid.NewGuid();

        // BuildStartOffset is -25 on MakeDto; -26 is earlier still.
        var result = await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive, earlyEntryStartOffset: -26));

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Early entry start offset must be between build start and 0 (exclusive).");
        await _repository.DidNotReceive().UpsertEventSettingsAsync(
            Arg.Any<EventSettings>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_EarlyEntryOffsetNotNegative_IsRefused()
    {
        var id = Guid.NewGuid();

        var result = await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive, earlyEntryStartOffset: 0));

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Early entry start offset must be between build start and 0 (exclusive).");
        await _repository.DidNotReceive().UpsertEventSettingsAsync(
            Arg.Any<EventSettings>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_AcceptsEarlyEntryStartOffset_WithinRange()
    {
        var id = Guid.NewGuid();

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive, earlyEntryStartOffset: -7));

        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e => e.EarlyEntryStartOffset == -7), Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_AllowsNullEarlyEntryStartOffset()
    {
        var id = Guid.NewGuid();

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive));

        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e => e.EarlyEntryStartOffset == null), Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_TellsEveryChangeListener()
    {
        // The gate date, the offsets and the active-event flip move derived dates for every
        // member at once, so every consuming section's listener gets told.
        var id = Guid.NewGuid();

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive, earlyEntryStartOffset: -7));

        // The id rides along: Shifts evicts that event's dashboard aggregates with it.
        _listenerOne.Received(1).EventSettingsChanged(id);
        _listenerTwo.Received(1).EventSettingsChanged(id);
    }

    [HumansFact]
    public async Task CreateActiveEventAsync_TellsEveryChangeListener()
    {
        // The seeder swaps the active cycle out from under EarlyEntry and Shifts. Their
        // caches key off the active event's dates, so the seam has to speak up too.
        _repository.GetActiveEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(MakeEntity(Guid.NewGuid()));

        var id = Guid.NewGuid();

        await BuildSut().CreateActiveEventAsync(
            MakeDto(id, EventSettingsStatus.Active));

        _listenerOne.Received(1).EventSettingsChanged(id);
        _listenerTwo.Received(1).EventSettingsChanged(id);
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_SaveRefused_TellsNoListener()
    {
        var id = Guid.NewGuid();
        _repository.AnyOtherActiveEventSettingsAsync(id, Arg.Any<CancellationToken>()).Returns(true);

        var result = await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Active));

        result.Succeeded.Should().BeFalse();
        _listenerOne.DidNotReceive().EventSettingsChanged(Arg.Any<Guid>());
        _listenerTwo.DidNotReceive().EventSettingsChanged(Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_AnotherRowActive_IsRefused()
    {
        var id = Guid.NewGuid();
        _repository.AnyOtherActiveEventSettingsAsync(id, Arg.Any<CancellationToken>()).Returns(true);

        var result = await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Active));

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Only one event settings row can be Active at a time — deactivate the current one first.");
        await _repository.DidNotReceive().UpsertEventSettingsAsync(
            Arg.Any<EventSettings>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        // A refused save is not audited — nothing happened for the Board to see.
        await _auditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_LetsTheAlreadyActiveRowSaveAgain()
    {
        // The guard excludes the row being saved, so re-saving the active row is
        // an ordinary edit — only a *second* active row is refused.
        var id = Guid.NewGuid();
        _repository.AnyOtherActiveEventSettingsAsync(id, Arg.Any<CancellationToken>()).Returns(false);

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Active));

        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e => e.Status == EventSettingsStatus.Active),
            Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_InactiveRow_SkipsActivationCheck()
    {
        // Leaving zero rows active is allowed — deactivating is how a cycle ends.
        var id = Guid.NewGuid();

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive));

        await _repository.DidNotReceive().AnyOtherActiveEventSettingsAsync(
            Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Any<EventSettings>(), Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_RefusesAWindowOverlappingAnotherEvent()
    {
        // Other event: build 2026-06-14 to strike 2026-07-18. The new one starts building on its last day.
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns([MakeEntity(Guid.NewGuid(), isActive: false)]);
        var settings = MakeDto(Guid.NewGuid(), EventSettingsStatus.Inactive) with
        {
            GateOpeningDate = new LocalDate(2026, 8, 12),
        };

        var result = await BuildSut().SaveEventSettingsAsync(settings);

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Nowhere 2026").And.Contain("2026-06-14 to 2026-07-18");
        await _repository.DidNotReceiveWithAnyArgs().UpsertEventSettingsAsync(default!, default);
    }

    [HumansFact]
    public async Task SaveEventSettingsAsync_NextYearsEvent_IsAllowed()
    {
        var id = Guid.NewGuid();
        var deleted = MakeEntity(Guid.NewGuid(), isActive: false);
        deleted.Status = EventSettingsStatus.Deleted;
        deleted.GateOpeningDate = new LocalDate(2027, 7, 8);
        var own = MakeEntity(id);
        own.GateOpeningDate = new LocalDate(2027, 7, 8);
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns([MakeEntity(Guid.NewGuid()), deleted, own]);
        var settings = MakeDto(id, EventSettingsStatus.Inactive) with { GateOpeningDate = new LocalDate(2027, 7, 8) };

        var result = await BuildSut().SaveEventSettingsAsync(settings);

        result.Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task ActivateEventSettingsAsync_OtherEvent_SwitchesActiveEvent()
    {
        var previous = MakeEntity(Guid.NewGuid(), isActive: false);
        var next = MakeEntity(Guid.NewGuid(), isActive: false);
        next.EventName = "Nowhere 2027";
        _repository.GetEventSettingsByIdAsync(next.Id, Arg.Any<CancellationToken>()).Returns(next);
        _repository.SetActiveEventSettingsAsync(next.Id, Now, Arg.Any<CancellationToken>()).Returns([previous, next]);

        var result = await BuildSut().ActivateEventSettingsAsync(next.Id);

        result.Succeeded.Should().BeTrue();
        await _repository.DidNotReceiveWithAnyArgs().UpsertEventSettingsAsync(default!, default);
        await _auditLog.Received(1).LogAsync(
            SettingsAuditActions.EventSettingsUpdated, Arg.Any<string>(), next.Id,
            "Event 'Nowhere 2027' made active; 'Nowhere 2026' set inactive.", Actor);
        _listenerOne.Received(1).EventSettingsChanged(previous.Id);
        _listenerOne.Received(1).EventSettingsChanged(next.Id);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ActivateEventSettingsAsync_RefusesAMissingOrDeletedEvent(bool exists)
    {
        var id = Guid.NewGuid();
        if (exists)
        {
            var deleted = MakeEntity(id, isActive: false);
            deleted.Status = EventSettingsStatus.Deleted;
            _repository.GetEventSettingsByIdAsync(id, Arg.Any<CancellationToken>()).Returns(deleted);
        }

        var result = await BuildSut().ActivateEventSettingsAsync(id);

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().SetActiveEventSettingsAsync(default, default);
        await _auditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    // Settings mints ids for new cycles with no existence check against Shifts: a Shifts knobs
    // row is created on demand, the first time a rota or knob edit needs one.

    [HumansFact]
    public async Task SaveEventSettingsAsync_NewRow_DoesNotAskShifts()
    {
        var id = Guid.NewGuid();

        await BuildSut().SaveEventSettingsAsync(
            MakeDto(id, EventSettingsStatus.Inactive));

        await _repository.Received(1).UpsertEventSettingsAsync(
            Arg.Is<EventSettings>(e => e.Id == id), Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ValueReadWrite_AnyKey_PassesToRepository()
    {
        _repository.GetValueAsync("Feature:Enabled", Arg.Any<CancellationToken>()).Returns("true");
        var sut = BuildSut();

        (await sut.GetValueAsync("Feature:Enabled"))
            .Should().Be("true");

        await sut.SetValueAsync("Feature:Enabled", "false");

        await _repository.Received(1).SetValueAsync(
            "Feature:Enabled", "false", Arg.Any<CancellationToken>());
    }

    // The timezone is one global setting; the copy on each event row is never read.

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_AnyRow_ReadsGlobalTimezone()
    {
        var row = MakeEntity(Guid.NewGuid());
        _repository.GetEventSettingsByIdAsync(row.Id, Arg.Any<CancellationToken>()).Returns(row);
        _repository.GetValueAsync(SettingKeys.EventTimeZoneId, Arg.Any<CancellationToken>()).Returns("Atlantic/Canary");

        var dto = await BuildSut().GetEventSettingsByIdAsync(row.Id);

        dto!.TimeZoneId.Should().Be("Atlantic/Canary");
    }

    [HumansFact]
    public async Task SaveTimeZoneAsync_KnownZone_StoresKey()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _repository.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns([MakeEntity(first), MakeEntity(second, isActive: false)]);

        var result = await BuildSut().SaveTimeZoneAsync("Atlantic/Canary");

        result.Succeeded.Should().BeTrue();
        await _repository.Received(1).SetValueAsync(SettingKeys.EventTimeZoneId, "Atlantic/Canary", Arg.Any<CancellationToken>());
        await _auditLog.Received(1).LogAsync(
            SettingsAuditActions.EventSettingsUpdated, SettingsAuditSubjectTypes.EventTimeZone, Guid.Empty,
            Arg.Is<string>(d => d.Contains("Europe/Madrid") && d.Contains("Atlantic/Canary")),
            Actor, Arg.Any<Guid?>(), Arg.Any<string?>());
        _listenerOne.Received(1).EventSettingsChanged(first);
        _listenerOne.Received(1).EventSettingsChanged(second);
    }

    [HumansFact]
    public async Task SaveTimeZoneAsync_UnknownZone_IsRefused()
    {
        var result = await BuildSut().SaveTimeZoneAsync("Mars/Olympus");

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().SetValueAsync(default!, default!);
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }
}
