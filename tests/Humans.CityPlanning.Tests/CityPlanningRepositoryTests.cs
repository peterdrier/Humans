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

    [HumansFact]
    public async Task GetOrCreateSettingsAsync_CreatesRow_WhenNotFound()
    {
        var now = Clock.GetCurrentInstant();

        var result = await _repo.GetOrCreateSettingsAsync(2027, now);

        result.Year.Should().Be(2027);
        result.PlacementOverride.Should().BeNull();
        result.UpdatedAt.Should().Be(now);
        (await CityPlanningDb.CityPlanningSettings.AsNoTracking().CountAsync(s => s.Year == 2027))
            .Should().Be(1);
    }

    [HumansFact]
    public async Task GetOrCreateSettingsAsync_IsIdempotent()
    {
        var now = Clock.GetCurrentInstant();
        await _repo.GetOrCreateSettingsAsync(2027, now);
        await _repo.GetOrCreateSettingsAsync(2027, now);

        (await CityPlanningDb.CityPlanningSettings.AsNoTracking().CountAsync(s => s.Year == 2027))
            .Should().Be(1);
    }

    [HumansFact]
    public async Task MutateSettingsAsync_CreatesRow_WhenMissing()
    {
        var now = Clock.GetCurrentInstant();

        await _repo.MutateSettingsAsync(2028, s => s.PlacementOverride = true, now);

        var result = await _repo.GetOrCreateSettingsAsync(2028, now);
        result.PlacementOverride.Should().BeTrue();
        result.UpdatedAt.Should().Be(now);
    }

    [HumansFact]
    public async Task MutateSettingsAsync_Change_SetsUpdatedAt()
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
            2026,
            s =>
            {
                s.PlacementOverride = true;
                s.OpenedAt = now;
            },
            now);

        var result = await _repo.GetOrCreateSettingsAsync(2026, now);
        result.PlacementOverride.Should().BeTrue();
        result.OpenedAt.Should().Be(now);
        result.UpdatedAt.Should().Be(now);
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
