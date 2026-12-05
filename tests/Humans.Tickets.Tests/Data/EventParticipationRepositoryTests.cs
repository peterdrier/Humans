using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Tickets.Tests.Data;

public sealed class EventParticipationRepositoryTests : IDisposable
{
    private static readonly Instant Now = Instant.FromUtc(2026, 7, 8, 12, 0);
    private readonly TicketsDbContext _db;
    private readonly EventParticipationRepository _repo;

    public EventParticipationRepositoryTests()
    {
        var options = TestDbOptions.InMemory<TicketsDbContext>();
        _db = new TicketsDbContext(options);
        _repo = new EventParticipationRepository(new TestDbContextFactory<TicketsDbContext>(options));
    }

    public void Dispose() => _db.Dispose();

    private static Guid EventIdOf(int year) => new(year, 0, 0, new byte[8]);

    private static ParticipationEventKey Key(int year = 2026, bool ownsUnstampedRows = true) =>
        new(EventIdOf(year), year, ownsUnstampedRows);

    private static EventParticipation Row(
        Guid userId, ParticipationStatus? status, ParticipationSource source,
        int year = 2026, Instant? checkedInAt = null, Instant? declaredAt = null, bool stamped = true) => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Year = year,
            EventSettingsId = stamped ? EventIdOf(year) : null,
            Status = status,
            Source = source,
            CheckedInAt = checkedInAt,
            DeclaredAt = declaredAt,
        };

    private async Task SeedAsync(params EventParticipation[] rows)
    {
        await _db.EventParticipations.AddRangeAsync(rows);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private Task<List<EventParticipation>> RowsAsync(Guid userId) =>
        _db.EventParticipations.AsNoTracking().Where(r => r.UserId == userId).ToListAsync();

    [HumansFact]
    public async Task Upsert_CreatesNewRecord_WhenNoneExists()
    {
        var userId = Guid.NewGuid();

        (await _repo.UpsertAsync(userId, Key(), ParticipationStatus.NotAttending, ParticipationSource.UserDeclared,
            Now, null)).Should().BeTrue();

        var row = (await RowsAsync(userId)).Should().ContainSingle().Subject;
        row.Status.Should().Be(ParticipationStatus.NotAttending);
        row.Source.Should().Be(ParticipationSource.UserDeclared);
        row.DeclaredAt.Should().Be(Now);
    }

    [HumansFact]
    public async Task Upsert_OverwritesNonAttendedRecord()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared, declaredAt: Now));

        await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Ticketed, ParticipationSource.TicketSync,
            null, null);

        var row = (await RowsAsync(userId)).Single();
        row.Status.Should().Be(ParticipationStatus.Ticketed);
        row.Source.Should().Be(ParticipationSource.TicketSync);
        row.DeclaredAt.Should().BeNull();
    }

    [HumansFact]
    public async Task Upsert_RefusesToDowngradeAttended()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Attended, ParticipationSource.TicketSync, checkedInAt: Now));

        (await _repo.UpsertAsync(userId, Key(), ParticipationStatus.NotAttending, ParticipationSource.UserDeclared,
            Now, null)).Should().BeFalse();

        (await RowsAsync(userId)).Single().Status.Should().Be(ParticipationStatus.Attended);
    }

    [HumansFact]
    public async Task Upsert_KnownArrival_IsNeverOverwritten()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Attended, ParticipationSource.AdminBackfill));

        (await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Attended, ParticipationSource.TicketSync,
            null, Now)).Should().BeTrue();
        (await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Attended, ParticipationSource.TicketSync,
            null, Now + Duration.FromHours(1))).Should().BeFalse();

        var row = (await RowsAsync(userId)).Single();
        row.CheckedInAt.Should().Be(Now);
        row.Source.Should().Be(ParticipationSource.AdminBackfill);
    }

    [HumansFact]
    public async Task Upsert_TicketedToAttended_FillsArrival()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Ticketed, ParticipationSource.TicketSync));

        await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Attended, ParticipationSource.TicketSync,
            null, Now);

        var row = (await RowsAsync(userId)).Single();
        row.Status.Should().Be(ParticipationStatus.Attended);
        row.CheckedInAt.Should().Be(Now);
    }

    [HumansFact]
    public async Task Upsert_OverwritesAClearedRow()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, null, ParticipationSource.UserDeclared));

        await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Ticketed, ParticipationSource.TicketSync,
            null, null);

        (await RowsAsync(userId)).Single().Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Clear_DeletesWhenSourceMatches()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Ticketed, ParticipationSource.TicketSync));

        (await _repo.ClearAsync(userId, Key(), ParticipationSource.TicketSync)).Should().BeTrue();

        (await RowsAsync(userId)).Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(ParticipationStatus.NotAttending, ParticipationSource.UserDeclared)]
    [Xunit.InlineData(ParticipationStatus.Attended, ParticipationSource.TicketSync)]
    public async Task Clear_OtherSourceOrAttended_IsRefused(ParticipationStatus status, ParticipationSource source)
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, status, source));

        (await _repo.ClearAsync(userId, Key(), ParticipationSource.TicketSync)).Should().BeFalse();

        (await RowsAsync(userId)).Single().Status.Should().Be(status);
    }

    [HumansFact]
    public async Task Backfill_AttendedRow_IsKept()
    {
        var newId = Guid.NewGuid();
        var existingId = Guid.NewGuid();
        var attendedId = Guid.NewGuid();
        await SeedAsync(
            Row(existingId, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared, year: 2025),
            Row(attendedId, ParticipationStatus.Attended, ParticipationSource.TicketSync, year: 2025));
        var entries = new List<(Guid UserId, ParticipationStatus Status)>
        {
            (newId, ParticipationStatus.Ticketed),
            (existingId, ParticipationStatus.Ticketed),
            (attendedId, ParticipationStatus.NotAttending),
        };

        (await _repo.BackfillAsync(Key(2025), entries)).Should().Equal(
            (newId, ParticipationStatus.Ticketed), (existingId, ParticipationStatus.Ticketed));
        (await _repo.BackfillAsync(Key(2025), entries)).Should().BeEmpty();

        (await RowsAsync(newId)).Single().Source.Should().Be(ParticipationSource.AdminBackfill);
        (await RowsAsync(existingId)).Single().Status.Should().Be(ParticipationStatus.Ticketed);
        (await RowsAsync(attendedId)).Single().Status.Should().Be(ParticipationStatus.Attended);
    }

    [HumansTheory]
    [Xunit.InlineData(ParticipationStatus.Ticketed, false)]
    [Xunit.InlineData(ParticipationStatus.Attended, false)]
    [Xunit.InlineData(ParticipationStatus.Attended, true)]
    public async Task Reassign_BothHaveRows_HigherPrecedenceWins(
        ParticipationStatus targetStatus, bool targetHasArrival)
    {
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var targetArrival = targetHasArrival ? Now + Duration.FromHours(1) : (Instant?)null;
        await SeedAsync(
            Row(sourceId, ParticipationStatus.Attended, ParticipationSource.TicketSync, checkedInAt: Now),
            Row(targetId, targetStatus, ParticipationSource.AdminBackfill, checkedInAt: targetArrival));

        await _repo.ReassignAsync(sourceId, targetId);

        (await RowsAsync(sourceId)).Should().BeEmpty();
        var row = (await RowsAsync(targetId)).Single();
        row.Status.Should().Be(ParticipationStatus.Attended);
        row.Source.Should().Be(targetStatus == ParticipationStatus.Ticketed
            ? ParticipationSource.TicketSync : ParticipationSource.AdminBackfill);
        row.CheckedInAt.Should().Be(targetArrival ?? Now);
    }

    [HumansFact]
    public async Task Reassign_SourceOnlyYears_MoveToTarget()
    {
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        await SeedAsync(
            Row(sourceId, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared, year: 2024),
            Row(sourceId, ParticipationStatus.Ticketed, ParticipationSource.TicketSync, year: 2025),
            Row(targetId, ParticipationStatus.Attended, ParticipationSource.TicketSync, year: 2025, checkedInAt: Now),
            Row(sourceId, null, ParticipationSource.UserDeclared, year: 2023));

        await _repo.ReassignAsync(sourceId, targetId);
        await _repo.ReassignAsync(sourceId, targetId);

        var target = await RowsAsync(targetId);
        target.Should().HaveCount(2);
        target.Single(r => r.Year == 2024).Status.Should().Be(ParticipationStatus.NotAttending);
        target.Single(r => r.Year == 2025).Status.Should().Be(ParticipationStatus.Attended);
        (await RowsAsync(sourceId)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Upsert_LegacyRow_StampsIt()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Ticketed, ParticipationSource.TicketSync, stamped: false));

        await _repo.UpsertAsync(userId, Key(), ParticipationStatus.Attended, ParticipationSource.TicketSync, null, Now);

        var row = (await RowsAsync(userId)).Single();
        row.Status.Should().Be(ParticipationStatus.Attended);
        row.EventSettingsId.Should().Be(EventIdOf(2026));
    }

    [HumansFact]
    public async Task Upsert_LegacyRowOfAnotherEvent_IsLeftAlone()
    {
        var userId = Guid.NewGuid();
        await SeedAsync(Row(userId, ParticipationStatus.Attended, ParticipationSource.TicketSync, stamped: false));

        (await _repo.UpsertAsync(userId, Key(ownsUnstampedRows: false), ParticipationStatus.NotAttending,
            ParticipationSource.UserDeclared, Now, null)).Should().BeTrue();

        var rows = await RowsAsync(userId);
        rows.Should().HaveCount(2);
        rows.Single(r => r.EventSettingsId is null).Status.Should().Be(ParticipationStatus.Attended);
    }

    [HumansFact]
    public async Task StampEventIds_StampsOnlyUnstampedRowsOfMappedYears()
    {
        var userId = Guid.NewGuid();
        var otherEvent = Guid.NewGuid();
        await SeedAsync(
            Row(userId, ParticipationStatus.Attended, ParticipationSource.TicketSync, year: 2024, stamped: false),
            Row(userId, ParticipationStatus.Attended, ParticipationSource.TicketSync, year: 2025, stamped: false),
            Row(userId, ParticipationStatus.Ticketed, ParticipationSource.TicketSync, year: 2026));

        (await _repo.GetUnstampedYearsAsync()).Should().BeEquivalentTo([2024, 2025]);
        (await _repo.StampEventIdsAsync(new Dictionary<int, Guid> { [2025] = otherEvent, [2026] = Guid.NewGuid() }))
            .Should().Be(1);

        var rows = await RowsAsync(userId);
        rows.Single(r => r.Year == 2024).EventSettingsId.Should().BeNull();
        rows.Single(r => r.Year == 2025).EventSettingsId.Should().Be(otherEvent);
        rows.Single(r => r.Year == 2026).EventSettingsId.Should().Be(EventIdOf(2026));
    }
}
