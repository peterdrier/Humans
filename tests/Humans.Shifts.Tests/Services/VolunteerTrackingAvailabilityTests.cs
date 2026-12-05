using Humans.Shifts.Domain;
using Humans.Audit.Contracts;
using AwesomeAssertions;
using Humans.Shifts.Services;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Shifts.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.Shifts.Tests.Services;

public sealed class VolunteerTrackingAvailabilityTests : ShiftsTestHarness
{
    private readonly VolunteerTrackingRepository _repo;
    private readonly VolunteerTrackingService _service;

    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 12, 0);

    public VolunteerTrackingAvailabilityTests()
        : base(TestNow)
    {
        _repo = new VolunteerTrackingRepository(ShiftsDb);
        _service = new VolunteerTrackingService(
            _repo,
            Substitute.For<IShiftManagementRepository>(),
            NewCalendarResolver(),
            Substitute.For<IUserService>(),
            Substitute.For<Humans.Tickets.Contracts.ITicketService>(),
            Clock,
            AuditLog);
    }

    [HumansTheory(Timeout = 10000)]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task SetAvailability_CreatesRecord(bool duplicateDays)
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();

        await _service.SetAvailabilityAsync(userId, esId,
            duplicateDays ? [-1, -3, -2, -3, -1] : [-3, -2, -1]);

        var record = await ShiftsDb.GeneralAvailability
            .AsNoTracking()
            .FirstOrDefaultAsync(g => g.UserId == userId && g.EventSettingsId == esId);
        record.Should().NotBeNull();
        record.AvailableDayOffsets.Should().Equal([-3, -2, -1]);
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.VolunteerAvailabilitySet,
            "GeneralAvailability", userId,
            $"EventSettingsId={esId}; AvailableDays=3; self-service update", userId,
            targetId: esId, targetType: "EventSettings");
    }

    [HumansFact]
    public async Task SetAvailability_UpdatesExistingRecord()
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();

        await _service.SetAvailabilityAsync(userId, esId, [-3, -2]);

        await _service.SetAvailabilityAsync(userId, esId, [0, 1, 2]);

        var records = await ShiftsDb.GeneralAvailability
            .AsNoTracking()
            .Where(g => g.UserId == userId && g.EventSettingsId == esId)
            .ToListAsync();
        records.Should().HaveCount(1);
        records[0].AvailableDayOffsets.Should().BeEquivalentTo([0, 1, 2]);
    }

    [HumansFact]
    public async Task SetAvailability_ClearedDays_AreAudited()
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        await _service.SetAvailabilityAsync(userId, esId, [-3, -2]);
        AuditLog.ClearReceivedCalls();

        await _service.SetAvailabilityAsync(userId, esId, []);

        var record = await ShiftsDb.GeneralAvailability.AsNoTracking().SingleAsync(
            g => g.UserId == userId && g.EventSettingsId == esId);
        record.AvailableDayOffsets.Should().BeEmpty();
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.VolunteerAvailabilityCleared,
            "GeneralAvailability", userId,
            $"EventSettingsId={esId}; AvailableDays=0; self-service update", userId,
            targetId: esId, targetType: "EventSettings");
    }

    [HumansFact]
    public async Task GetAvailableVolunteers_ReturnsMatchingDayOffset()
    {
        var user1Id = Guid.NewGuid();
        var user2Id = Guid.NewGuid();
        var user3Id = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();

        await _service.SetAvailabilityAsync(user1Id, esId, [-3, -2, -1]);
        await _service.SetAvailabilityAsync(user2Id, esId, [-2, 0, 1]);
        await _service.SetAvailabilityAsync(user3Id, esId, [0, 1, 2]);

        var available = await _service.GetAvailableForDayAsync(esId, -2);
        available.Should().HaveCount(2);
        available.Select(a => a.UserId).Should().BeEquivalentTo([user1Id, user2Id]);
    }

    [HumansTheory]
    [Xunit.InlineData(-15, false)]
    [Xunit.InlineData(10, false)]
    [Xunit.InlineData(int.MinValue, false)]
    [Xunit.InlineData(int.MaxValue, false)]
    [Xunit.InlineData(-14, true)]
    [Xunit.InlineData(9, true)]
    public async Task SetAvailability_ValidatesAllDaysBeforeReplacingSavedSelection(int dayOffset, bool valid)
    {
        var userId = Guid.NewGuid();
        var eventId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        await _service.SetAvailabilityAsync(userId, eventId, [-3]);
        AuditLog.ClearReceivedCalls();

        var saved = await _service.SetAvailabilityAsync(userId, eventId, [-2, dayOffset]);

        saved.Should().Be(valid);
        var row = await ShiftsDb.GeneralAvailability.AsNoTracking().SingleAsync(
            g => g.UserId == userId && g.EventSettingsId == eventId);
        row.AvailableDayOffsets.Should().BeEquivalentTo(valid ? new[] { -2, dayOffset } : [-3]);
        if (!valid)
        {
            AuditLog.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansFact]
    public async Task SetAvailability_UnknownCalendar_DoesNotCreateRow()
    {
        var userId = Guid.NewGuid();

        await _service.SetAvailabilityAsync(userId, Guid.NewGuid(), []);

        (await ShiftsDb.GeneralAvailability.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    private static readonly Guid Coordinator = Guid.NewGuid();

    [HumansFact]
    public async Task SetDayAvailability_AddsOffset_PreservingExisting()
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        await _service.SetAvailabilityAsync(userId, esId, [-3]);

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, -2, true, Coordinator);

        changed.Should().BeTrue();
        var rec = await ShiftsDb.GeneralAvailability.AsNoTracking()
            .FirstAsync(g => g.UserId == userId && g.EventSettingsId == esId);
        rec.AvailableDayOffsets.Should().BeEquivalentTo([-3, -2]);
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.VolunteerAvailabilitySet, nameof(GeneralAvailability), userId,
            "DayOffset=-2; marked available by coordinator", Coordinator);
    }

    [HumansTheory]
    [Xunit.InlineData(-2, false)]
    [Xunit.InlineData(-15, false)]
    [Xunit.InlineData(0, false)]
    [Xunit.InlineData(-2, true)]
    public async Task SetDayAvailability_RemovesOffset(int dayOffset, bool duplicateDays)
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        // Seed retained data from before the calendar bounds were enforced.
        await _repo.UpsertAvailabilityAsync(userId, esId,
            duplicateDays ? [-3, dayOffset, dayOffset, -3] : [-3, dayOffset], TestNow);

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, dayOffset, false, Coordinator);

        changed.Should().BeTrue();
        var rec = await ShiftsDb.GeneralAvailability.AsNoTracking()
            .FirstAsync(g => g.UserId == userId && g.EventSettingsId == esId);
        rec.AvailableDayOffsets.Should().BeEquivalentTo([-3]);
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.VolunteerAvailabilityCleared, nameof(GeneralAvailability), userId,
            $"DayOffset={dayOffset}; availability cleared by coordinator", Coordinator);
    }

    [HumansTheory]
    [Xunit.InlineData(-14)]
    [Xunit.InlineData(-1)]
    public async Task SetDayAvailability_CreatesRowWhenNoneExists(int dayOffset)
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, dayOffset, true, Coordinator);

        changed.Should().BeTrue();
        var rec = await ShiftsDb.GeneralAvailability.AsNoTracking()
            .FirstOrDefaultAsync(g => g.UserId == userId && g.EventSettingsId == esId);
        rec.Should().NotBeNull();
        rec.AvailableDayOffsets.Should().BeEquivalentTo([dayOffset]);
    }

    [HumansTheory]
    [Xunit.InlineData(-15, false)]
    [Xunit.InlineData(0, false)]
    [Xunit.InlineData(2, false)]
    [Xunit.InlineData(-2, true)]
    public async Task SetDayAvailability_RejectsOffsetOutsideKnownBuildPeriod(int dayOffset, bool missingCalendar)
    {
        var userId = Guid.NewGuid();
        var esId = missingCalendar ? Guid.NewGuid() : SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, dayOffset, true, Coordinator);

        changed.Should().BeFalse();
        var rec = await ShiftsDb.GeneralAvailability.AsNoTracking()
            .FirstOrDefaultAsync(g => g.UserId == userId && g.EventSettingsId == esId);
        rec.Should().BeNull(); // no-op, no row created
    }

    [HumansFact]
    public async Task SetDayAvailability_NoOp_WhenAddingAlreadyPresentOffset()
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        await _service.SetAvailabilityAsync(userId, esId, [-2]);

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, -2, true, Coordinator);

        changed.Should().BeFalse();
        await AuditLog.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Coordinator,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetDayAvailability_NoOp_WhenRemovingAbsentOffset()
    {
        var userId = Guid.NewGuid();
        var esId = SeedEventSettings();
        await ShiftsDb.SaveChangesAsync();
        await _service.SetAvailabilityAsync(userId, esId, [-3]);

        var changed = await _service.SetDayAvailabilityAsync(
            userId, esId, -2, false, Coordinator);

        changed.Should().BeFalse();
        await AuditLog.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Coordinator,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Reassign_Collision_KeepsSurvivorRow()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var sourceOnlyEvent = SeedEventSettings();
        var sharedEvent = SeedEventSettings();
        ShiftsDb.VolunteerBuildStatuses.AddRange(
            new VolunteerBuildStatus { Id = Guid.NewGuid(), UserId = source, EventSettingsId = sourceOnlyEvent, Notes = "source-only" },
            new VolunteerBuildStatus { Id = Guid.NewGuid(), UserId = source, EventSettingsId = sharedEvent, Notes = "source-shared" },
            new VolunteerBuildStatus { Id = Guid.NewGuid(), UserId = target, EventSettingsId = sharedEvent, Notes = "survivor" });
        await ShiftsDb.SaveChangesAsync();

        await _service.ReassignAsync(source, target, Guid.NewGuid(), TestNow, CancellationToken.None);

        var rows = await ShiftsDb.VolunteerBuildStatuses.AsNoTracking().ToListAsync();
        rows.Should().OnlyContain(r => r.UserId == target);
        rows.Select(r => r.Notes).Should().BeEquivalentTo(["source-only", "survivor"]);
    }

    private Guid SeedEventSettings()
    {
        var es = new EventSettings
        {
            Id = Guid.NewGuid(),
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        Calendars[es.Id] = new TestEventCalendar
        {
            Id = es.Id,
            EventName = "Test Event",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = true,
        };
        ShiftsDb.EventSettings.Add(es);
        return es.Id;
    }
}
