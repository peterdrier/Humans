using Humans.Shifts.Domain;
using AwesomeAssertions;
using Humans.Shifts.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;

using Humans.Shifts.Contracts;
namespace Humans.Shifts.Tests.Repositories;

public sealed class ShiftRepositoryManagementTests : IDisposable
{
    private static readonly Instant TestNow = Instant.FromUtc(2026, 4, 1, 12, 0);

    private readonly ShiftsDbContext _shiftsDbContext;
    private readonly ShiftRepository _repo;
    private readonly FakeClock _clock = new(TestNow);

    public ShiftRepositoryManagementTests()
    {
        var shiftsOptions = TestDbOptions.InMemory<ShiftsDbContext>();
        _shiftsDbContext = new ShiftsDbContext(shiftsOptions);
        _repo = new ShiftRepository(new TestDbContextFactory<ShiftsDbContext>(shiftsOptions), _shiftsDbContext, _clock);
    }

    public void Dispose() => _shiftsDbContext.Dispose();

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_ReturnsRowForItsId()
    {
        var es = NewEvent();
        await _shiftsDbContext.EventSettings.AddAsync(es);
        await _shiftsDbContext.SaveChangesAsync();

        var result = await _repo.GetEventSettingsByIdAsync(es.Id);

        result.Should().NotBeNull();
        result.Id.Should().Be(es.Id);
    }

    [HumansFact]
    public async Task GetEventSettingsByIdAsync_UnknownId_ReturnsNull()
    {
        var result = await _repo.GetEventSettingsByIdAsync(Guid.NewGuid());

        result.Should().BeNull();
    }

    [HumansFact(Timeout = 10000)]
    public async Task GetShiftDayOffsetsForRotaAsync_ReturnsDistinctDays()
    {
        var (_, rota) = await SeedRotaAsync(RotaPeriod.Build);
        await _shiftsDbContext.Shifts.AddRangeAsync(
            NewShift(rota, dayOffset: -3),
            NewShift(rota, dayOffset: -2),
            NewShift(rota, dayOffset: -2)); // duplicate day
        await _shiftsDbContext.SaveChangesAsync();

        var days = await _repo.GetShiftDayOffsetsForRotaAsync(rota.Id);

        days.Should().BeEquivalentTo([-3, -2]);
    }

    [HumansTheory]
    [Xunit.InlineData(40, false)]
    [Xunit.InlineData(48, true)]
    public async Task ConfirmedShiftsInRange_EarlierStart_IncludedOnlyIfOverlapping(int durationHours, bool overlaps)
    {
        var (settings, rota) = await SeedRotaAsync(RotaPeriod.Event);
        var calendar = BurnFixtures.Burn(id: settings.Id,
            gateOpeningDate: new LocalDate(2026, 7, 1), timeZoneId: "Europe/Madrid");
        var shift = NewShift(rota, dayOffset: 0);
        shift.IsAllDay = false;
        shift.StartTime = new LocalTime(8, 0);
        shift.Duration = Duration.FromHours(durationHours);
        var userId = Guid.NewGuid();
        _shiftsDbContext.Shifts.Add(shift);
        _shiftsDbContext.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftId = shift.Id,
            Status = SignupStatus.Confirmed,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });
        await _shiftsDbContext.SaveChangesAsync();
        var day = calendar.GateOpeningDate.PlusDays(2);

        var rows = await _repo.GetConfirmedShiftsInRangeAsync(calendar.Id, calendar, day, day, null, CancellationToken.None);

        if (overlaps)
        {
            var row = rows.Should().ContainSingle().Subject;
            row.UserId.Should().Be(userId);
            row.StartsAtUtc.Should().Be(shift.GetAbsoluteStart(calendar));
            row.EndsAtUtc.Should().Be(shift.GetAbsoluteEnd(calendar));
        }
        else
        {
            // Forty hours ends exactly at the requested day's midnight, which is exclusive.
            rows.Should().BeEmpty();
        }
    }

    [HumansFact]
    public async Task SaveRotaAsync_UpdatesRotaWithoutRewritingLoadedShifts()
    {
        var (_, rota) = await SeedRotaAsync(RotaPeriod.Build);
        var shift = NewShift(rota, dayOffset: -3);
        _shiftsDbContext.Shifts.Add(shift);
        await _shiftsDbContext.SaveChangesAsync();

        var edit = await _repo.GetRotaAsync(rota.Id, RotaReadShape.Shifts);
        edit.Should().NotBeNull();
        edit.Name = "Updated rota";
        edit.IsVisibleToVolunteers = false;

        shift.Description = "Updated shift";
        shift.MinVolunteers = 2;
        await _shiftsDbContext.SaveChangesAsync();

        await _repo.SaveRotaAsync(edit, EntityMutationMode.Update);

        _shiftsDbContext.ChangeTracker.Clear();
        var saved = await _shiftsDbContext.Rotas.Include(r => r.Shifts).SingleAsync();
        saved.Name.Should().Be("Updated rota");
        saved.IsVisibleToVolunteers.Should().BeFalse();
        saved.Shifts.Should().ContainSingle().Which.Description.Should().Be("Updated shift");
        saved.Shifts.Single().MinVolunteers.Should().Be(2);
    }

    [HumansFact]
    public async Task SaveShiftAsync_UpdatesShiftWithoutRewritingLoadedRota()
    {
        var (_, rota) = await SeedRotaAsync(RotaPeriod.Build);
        var shift = NewShift(rota, dayOffset: -3);
        _shiftsDbContext.Shifts.Add(shift);
        await _shiftsDbContext.SaveChangesAsync();

        var edit = await _repo.GetShiftAsync(shift.Id, ShiftReadShape.Rota);
        edit.Should().NotBeNull();
        edit.Description = "Updated shift";
        edit.MinVolunteers = 2;

        rota.Name = "Updated rota";
        rota.IsVisibleToVolunteers = false;
        await _shiftsDbContext.SaveChangesAsync();

        await _repo.SaveShiftAsync(edit, EntityMutationMode.Update);

        _shiftsDbContext.ChangeTracker.Clear();
        var saved = await _shiftsDbContext.Shifts.Include(s => s.Rota).SingleAsync();
        saved.Description.Should().Be("Updated shift");
        saved.MinVolunteers.Should().Be(2);
        saved.Rota.Name.Should().Be("Updated rota");
        saved.Rota.IsVisibleToVolunteers.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetConfirmedSignupCountsByShiftAsync_EmptyInput_ReturnsEmpty()
    {
        var result = await _repo.GetConfirmedSignupCountsByShiftAsync([]);
        result.Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData("first_aid", "firstXaid")]
    [Xunit.InlineData("100% ready", "100X ready")]
    [Xunit.InlineData("a\\b", "ab")]
    public async Task GetOrCreateTagAsync_CaseVariant_ReusesTag(string name, string otherName)
    {
        var other = new ShiftTag { Id = Guid.NewGuid(), Name = otherName };
        _shiftsDbContext.ShiftTags.Add(other);
        await _shiftsDbContext.SaveChangesAsync();

        var created = await _repo.GetOrCreateTagAsync(name);
        var reused = await _repo.GetOrCreateTagAsync(name.ToUpperInvariant());

        created.Id.Should().NotBe(other.Id);
        created.Name.Should().Be(name);
        reused.Id.Should().Be(created.Id);
        (await _shiftsDbContext.ShiftTags.AsNoTracking().CountAsync())
            .Should().Be(2);
    }

    [HumansTheory]
    [Xunit.InlineData("first_aid", "firstXaid")]
    [Xunit.InlineData("100% ready", "100X ready")]
    [Xunit.InlineData("a\\b", "ab")]
    public async Task GetTagsAsync_SearchesLiteralNameFragments(string query, string otherName)
    {
        var matching = new ShiftTag { Id = Guid.NewGuid(), Name = "Before " + query + " after" };
        var other = new ShiftTag { Id = Guid.NewGuid(), Name = "Before " + otherName + " after" };
        _shiftsDbContext.ShiftTags.AddRange(matching, other);
        await _shiftsDbContext.SaveChangesAsync();

        var result = await _repo.GetTagsAsync(query.ToUpperInvariant());

        result.Should().ContainSingle().Which.Id.Should().Be(matching.Id);
    }

    [HumansFact]
    public async Task SetVolunteerTagPreferencesAsync_ReplacesExisting()
    {
        var userId = Guid.NewGuid();
        var tagA = new ShiftTag { Id = Guid.NewGuid(), Name = "A" };
        var tagB = new ShiftTag { Id = Guid.NewGuid(), Name = "B" };
        var tagC = new ShiftTag { Id = Guid.NewGuid(), Name = "C" };
        await _shiftsDbContext.ShiftTags.AddRangeAsync(tagA, tagB, tagC);
        _shiftsDbContext.VolunteerTagPreferences.Add(new VolunteerTagPreference
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftTagId = tagA.Id,
        });
        await _shiftsDbContext.SaveChangesAsync();

        await _repo.SetVolunteerTagPreferencesAsync(userId, [tagB.Id, tagC.Id]);

        _shiftsDbContext.ChangeTracker.Clear();
        var preferences = await _shiftsDbContext.VolunteerTagPreferences
            .AsNoTracking()
            .Where(v => v.UserId == userId)
            .Select(v => v.ShiftTagId)
            .ToListAsync();
        preferences.Should().BeEquivalentTo([tagB.Id, tagC.Id]);
    }

    [HumansFact]
    public async Task SetVolunteerTagPreferencesAsync_DeduplicatesTagIds()
    {
        // A duplicate tag id in the posted list must not insert two rows for the
        // same (UserId, ShiftTagId) — that violates IX_volunteer_tag_preferences_user_tag_unique
        // in PostgreSQL and 500s the whole profile save.
        var userId = Guid.NewGuid();
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "A" };
        _shiftsDbContext.ShiftTags.Add(tag);
        await _shiftsDbContext.SaveChangesAsync();

        await _repo.SetVolunteerTagPreferencesAsync(userId, [tag.Id, tag.Id]);

        _shiftsDbContext.ChangeTracker.Clear();
        var preferences = await _shiftsDbContext.VolunteerTagPreferences
            .AsNoTracking()
            .Where(v => v.UserId == userId)
            .Select(v => v.ShiftTagId)
            .ToListAsync();
        preferences.Should().ContainSingle().Which.Should().Be(tag.Id);
    }

    [HumansFact]
    public async Task ReassignTagPrefs_SameTagPreference_TargetWins()
    {
        // Both source and target already prefer the same tag — the fold must
        // drop the source's row rather than insert a second (UserId, ShiftTagId)
        // row and violate IX_volunteer_tag_preferences_user_tag_unique.
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "A" };
        await _shiftsDbContext.ShiftTags.AddAsync(tag);
        await _shiftsDbContext.VolunteerTagPreferences.AddRangeAsync(
            new VolunteerTagPreference { Id = Guid.NewGuid(), UserId = sourceUserId, ShiftTagId = tag.Id },
            new VolunteerTagPreference { Id = Guid.NewGuid(), UserId = targetUserId, ShiftTagId = tag.Id });
        await _shiftsDbContext.SaveChangesAsync();

        await _repo.ReassignProfilesToUserAsync(
            sourceUserId, targetUserId, TestNow);

        _shiftsDbContext.ChangeTracker.Clear();
        var targetPrefs = await _shiftsDbContext.VolunteerTagPreferences
            .AsNoTracking()
            .Where(v => v.UserId == targetUserId)
            .ToListAsync();
        targetPrefs.Should().ContainSingle("the duplicate on the source must be dropped, not merged");

        var sourcePrefs = await _shiftsDbContext.VolunteerTagPreferences
            .AsNoTracking()
            .Where(v => v.UserId == sourceUserId)
            .ToListAsync();
        sourcePrefs.Should().BeEmpty("the source row was folded away, not left orphaned");
    }

    [HumansFact]
    public async Task AddRotasAsync_TaggedRotaWithShifts_PersistsWholeGraph()
    {
        var es = NewEvent();
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "Heavy lifting" };
        _shiftsDbContext.EventSettings.Add(es);
        _shiftsDbContext.ShiftTags.Add(tag);
        await _shiftsDbContext.SaveChangesAsync();
        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = Guid.NewGuid(),
            Name = "Copied",
            Period = RotaPeriod.Build,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        rota.Shifts.Add(NewShift(rota, dayOffset: -3));
        rota.Shifts.Add(NewShift(rota, dayOffset: -2));

        await _repo.AddRotasAsync([(rota, [tag.Id])]);

        var saved = await _repo.GetRotaRowsAsync([rota.Id]);
        saved.Should().ContainSingle();
        saved[0].Shifts.Should().HaveCount(2);
        saved[0].Tags.Select(t => t.Id).Should().Equal(tag.Id);
    }

    private EventSettings NewEvent() => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = TestNow,
        UpdatedAt = TestNow,
    };

    private async Task<(EventSettings es, Rota rota)> SeedRotaAsync(RotaPeriod period)
    {
        var es = NewEvent();
        _shiftsDbContext.EventSettings.Add(es);

        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = Guid.NewGuid(),
            Name = "Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = period,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        _shiftsDbContext.Rotas.Add(rota);
        await _shiftsDbContext.SaveChangesAsync();
        return (es, rota);
    }

    private Shift NewShift(Rota rota, int dayOffset) => new()
    {
        Id = Guid.NewGuid(),
        RotaId = rota.Id,
        DayOffset = dayOffset,
        IsAllDay = true,
        // StartTime/Duration are don't-care for IsAllDay rows; store midnight/24h sentinel.
        StartTime = LocalTime.Midnight,
        Duration = Duration.FromHours(24),
        MinVolunteers = 1,
        MaxVolunteers = 5,
        CreatedAt = TestNow,
        UpdatedAt = TestNow,
    };
}
