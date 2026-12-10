using AwesomeAssertions;
using Humans.CityPlanning.Domain;
using Humans.CityPlanning.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.CityPlanning.Tests;

public sealed class CityPlanningRepositoryTests : CityPlanningTestBase
{
    private readonly CityPlanningRepository _repo;

    public CityPlanningRepositoryTests()
    {
        _repo = new CityPlanningRepository(CityPlanningDbFactory);
    }

    [HumansFact]
    public async Task SavePolygonAndAppendHistoryAsync_SecondCall_AppendsHistory()
    {
        var campSeasonId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            campSeasonId, """{"type":"Feature","v":1}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());
        Clock.Advance(Duration.FromSeconds(1));
        await _repo.SavePolygonAsync(
            campSeasonId, """{"type":"Feature","v":2}""", 200.0, userId, "Saved", Clock.GetCurrentInstant());

        (await CityPlanningDb.CampPolygons.AsNoTracking().CountAsync(p => p.CampSeasonId == campSeasonId))
            .Should().Be(1);
        (await CityPlanningDb.CampPolygonHistories.AsNoTracking().CountAsync(h => h.CampSeasonId == campSeasonId))
            .Should().Be(2);

        var polygon = await CityPlanningDb.CampPolygons.AsNoTracking().SingleAsync();
        polygon.AreaSqm.Should().Be(200.0);
    }

    [HumansFact]
    public async Task GetPolygonsByCampSeasonIdsAsync_ReturnsMatchingRowsOnly()
    {
        var matching = Guid.NewGuid();
        var other = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            matching, """{}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());
        await _repo.SavePolygonAsync(
            other, """{}""", 200.0, userId, "Saved", Clock.GetCurrentInstant());

        var result = await _repo.GetPolygonsByCampSeasonIdsAsync([matching]);

        result.Should().HaveCount(1);
        result[0].CampSeasonId.Should().Be(matching);
    }

    [HumansFact]
    public async Task GetPolygonsByCampSeasonIdsAsync_EmptyInput_ReturnsEmpty()
    {
        var result = await _repo.GetPolygonsByCampSeasonIdsAsync([]);
        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetCampSeasonIdsWithPolygonAsync_ReturnsMatchingIdsOnly()
    {
        var withPolygon = Guid.NewGuid();
        var withoutPolygon = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            withPolygon, """{}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());

        var result = await _repo.GetCampSeasonIdsWithPolygonAsync([withPolygon, withoutPolygon]);

        result.Should().ContainSingle().Which.Should().Be(withPolygon);
    }

    [HumansFact(Timeout = 10000)]
    public async Task GetHistoryForCampSeasonAsync_CampSeason_ReturnsAllEntries()
    {
        // Ordering is the controller's job, so the repository guarantees membership only.
        var campSeasonId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            campSeasonId, """{}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());
        Clock.Advance(Duration.FromSeconds(1));
        await _repo.SavePolygonAsync(
            campSeasonId, """{}""", 200.0, userId, "Saved", Clock.GetCurrentInstant());

        var result = await _repo.GetHistoryForCampSeasonAsync(campSeasonId);

        result.Should().HaveCount(2);
        result.Select(h => h.AreaSqm).Should().BeEquivalentTo([100.0, 200.0]);
    }

    [HumansFact]
    public async Task GetHistoryEntryAsync_DoesNotCrossCampSeasonId()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            a, """{}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());
        var historyA = (await _repo.GetHistoryForCampSeasonAsync(a)).Single();

        var result = await _repo.GetHistoryEntryAsync(b, historyA.Id);

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task DeletePolygonsForCampSeasonsAsync_NamedSeasons_RemovesOnlyThose()
    {
        var deleted = Guid.NewGuid();
        var kept = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await _repo.SavePolygonAsync(
            deleted, """{}""", 100.0, userId, "Saved", Clock.GetCurrentInstant());
        Clock.Advance(Duration.FromSeconds(1));
        await _repo.SavePolygonAsync(
            deleted, """{}""", 150.0, userId, "Saved", Clock.GetCurrentInstant());
        await _repo.SavePolygonAsync(
            kept, """{}""", 200.0, userId, "Saved", Clock.GetCurrentInstant());

        // One polygon plus its two history rows.
        var removed = await _repo.DeletePolygonsForCampSeasonsAsync([deleted]);

        removed.Should().Be(3);
        (await _repo.GetPolygonsByCampSeasonIdsAsync([deleted])).Should().BeEmpty();
        (await _repo.GetHistoryForCampSeasonAsync(deleted)).Should().BeEmpty();
        (await _repo.GetPolygonsByCampSeasonIdsAsync([kept])).Should().ContainSingle();
        (await _repo.GetHistoryForCampSeasonAsync(kept)).Should().ContainSingle();
    }

    [HumansFact]
    public async Task DeletePolygonsForCampSeasonsAsync_EmptyInput_IsNoOp()
    {
        var campSeasonId = Guid.NewGuid();
        await _repo.SavePolygonAsync(
            campSeasonId, """{}""", 100.0, Guid.NewGuid(), "Saved", Clock.GetCurrentInstant());

        var removed = await _repo.DeletePolygonsForCampSeasonsAsync([]);

        removed.Should().Be(0);
        (await _repo.GetPolygonsByCampSeasonIdsAsync([campSeasonId])).Should().ContainSingle();
    }

    [HumansFact]
    public async Task DeletePolygonsForCampSeasonsAsync_UnknownSeason_ReturnsZero()
    {
        var removed = await _repo.DeletePolygonsForCampSeasonsAsync([Guid.NewGuid()]);
        removed.Should().Be(0);
    }

    private static CityPlanningEventKey KeyOf(int year, bool ownsUnstampedRows = true) => new(EventIdOf(year), year, ownsUnstampedRows);

    [HumansFact]
    public async Task MutateSettingsAsync_CreatesStampedRow_WhenMissing()
    {
        var now = Clock.GetCurrentInstant();

        var id = await _repo.MutateSettingsAsync(KeyOf(2028), s => s.PlacementOverride = true, now);

        var result = await _repo.GetSettingsAsync(KeyOf(2028));
        result!.Id.Should().Be(id);
        result.Year.Should().Be(2028);
        result.EventSettingsId.Should().Be(EventIdOf(2028));
        result.PlacementOverride.Should().BeTrue();
        result.UpdatedAt.Should().Be(now);
    }

    [HumansFact]
    public async Task MutateSettingsAsync_Twice_KeepsOneRow()
    {
        var now = Clock.GetCurrentInstant();
        await _repo.MutateSettingsAsync(KeyOf(2027), _ =>
        {
        }, now);
        await _repo.MutateSettingsAsync(KeyOf(2027), _ =>
        {
        }, now);

        (await CityPlanningDb.CityPlanningSettings.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task MutateSettingsAsync_LegacyRow_StampsIt()
    {
        CityPlanningDb.CityPlanningSettings.Add(new CityPlanningSettings
        {
            Year = 2026,
            UpdatedAt = Clock.GetCurrentInstant()
        });
        await CityPlanningDb.SaveChangesAsync();

        Clock.Advance(Duration.FromSeconds(10));
        var now = Clock.GetCurrentInstant();

        await _repo.MutateSettingsAsync(
            KeyOf(2026),
            s =>
            {
                s.PlacementOverride = true;
                s.OpenedAt = now;
            },
            now);

        var result = await CityPlanningDb.CityPlanningSettings.AsNoTracking().SingleAsync();
        result.EventSettingsId.Should().Be(EventIdOf(2026));
        result.PlacementOverride.Should().BeTrue();
        result.OpenedAt.Should().Be(now);
        result.UpdatedAt.Should().Be(now);
    }

    [HumansFact]
    public async Task GetSettingsAsync_LegacyRowOfAnotherEvent_IsNotRead()
    {
        CityPlanningDb.CityPlanningSettings.Add(new CityPlanningSettings
        {
            Year = 2026,
            PlacementOverride = true,
            UpdatedAt = Clock.GetCurrentInstant()
        });
        await CityPlanningDb.SaveChangesAsync();

        (await _repo.GetSettingsAsync(KeyOf(2026, ownsUnstampedRows: false))).Should().BeNull();
        (await _repo.GetSettingsAsync(KeyOf(2026))).Should().NotBeNull();
    }

    [HumansFact]
    public async Task StampEventIdsAsync_StampsOnlyUnstampedRowsOfMappedYears()
    {
        var now = Clock.GetCurrentInstant();
        CityPlanningDb.CityPlanningSettings.AddRange(
            new CityPlanningSettings { Year = 2025, UpdatedAt = now },
            new CityPlanningSettings { Year = 2024, UpdatedAt = now });
        await CityPlanningDb.SaveChangesAsync();

        var stamped = await _repo.StampEventIdsAsync(new Dictionary<int, Guid> { [2025] = EventIdOf(2025) });

        stamped.Should().Be(1);
        (await _repo.GetUnstampedSettingsAsync()).Should().ContainSingle().Which.Year.Should().Be(2024);
    }

    [HumansFact]
    public async Task DeleteHistoryBeforeAsync_KeepsCurrentPolygon()
    {
        var campSeasonId = Guid.NewGuid();
        var oldSave = Clock.GetCurrentInstant();
        await _repo.SavePolygonAsync(campSeasonId, """{"v":1}""", 100.0, Guid.NewGuid(), "Saved", oldSave);

        var removed = await _repo.DeleteHistoryBeforeAsync(oldSave.Plus(Duration.FromDays(1)));

        removed.Should().Be(1);
        (await CityPlanningDb.CampPolygonHistories.AsNoTracking().CountAsync()).Should().Be(0);
        (await CityPlanningDb.CampPolygons.AsNoTracking().SingleAsync()).CampSeasonId.Should().Be(campSeasonId);
    }
}
