using Humans.Base.Data;
using Humans.CityPlanning.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.CityPlanning.Data;

internal sealed class CityPlanningRepository(IDbContextFactory<CityPlanningDbContext> factory) : SectionRepository<CityPlanningDbContext>(factory), ICityPlanningRepository
{
    public async Task<IReadOnlyList<CampPolygon>> GetPolygonsByCampSeasonIdsAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default)
    {
        if (campSeasonIds.Count == 0)
        {
            return [];
        }

        await using var ctx = await CreateDbContextAsync(ct);
        return await ctx.CampPolygons
            .AsNoTracking()
            .Where(p => campSeasonIds.Contains(p.CampSeasonId))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetCampSeasonIdsWithPolygonAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default)
    {
        if (campSeasonIds.Count == 0)
        {
            return [];
        }

        await using var ctx = await CreateDbContextAsync(ct);
        return await ctx.CampPolygons
            .AsNoTracking()
            .Where(p => campSeasonIds.Contains(p.CampSeasonId))
            .Select(p => p.CampSeasonId)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CampPolygonHistory>> GetHistoryForCampSeasonAsync(
        Guid campSeasonId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        // Unordered: the controller sorts for display.
        return await ctx.CampPolygonHistories
            .AsNoTracking()
            .Where(h => h.CampSeasonId == campSeasonId)
            .ToListAsync(ct);
    }

    public async Task<CampPolygonHistory?> GetHistoryEntryAsync(
        Guid campSeasonId, Guid historyId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.CampPolygonHistories
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.Id == historyId && h.CampSeasonId == campSeasonId, ct), ct);

    public async Task<CampPolygon> SavePolygonAsync(
        Guid campSeasonId,
        string geoJson,
        double areaSqm,
        Guid modifiedByUserId,
        string note,
        Instant now,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);

        var polygon = await ctx.CampPolygons
            .FirstOrDefaultAsync(p => p.CampSeasonId == campSeasonId, ct);

        if (polygon is null)
        {
            polygon = new CampPolygon
            {
                CampSeasonId = campSeasonId,
                GeoJson = geoJson,
                AreaSqm = areaSqm,
                LastModifiedByUserId = modifiedByUserId,
                LastModifiedAt = now,
            };
            ctx.CampPolygons.Add(polygon);
        }
        else
        {
            polygon.GeoJson = geoJson;
            polygon.AreaSqm = areaSqm;
            polygon.LastModifiedByUserId = modifiedByUserId;
            polygon.LastModifiedAt = now;
        }

        var history = new CampPolygonHistory
        {
            CampSeasonId = campSeasonId,
            GeoJson = geoJson,
            AreaSqm = areaSqm,
            ModifiedByUserId = modifiedByUserId,
            ModifiedAt = now,
            Note = note,
        };
        ctx.CampPolygonHistories.Add(history);

        await ctx.SaveChangesAsync(ct);

        // Detach so callers cannot mutate through a disposed context.
        ctx.Entry(polygon).State = EntityState.Detached;
        return polygon;
    }

    public async Task<int> DeleteHistoryBeforeAsync(Instant cutoff, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.CampPolygonHistories.Where(h => h.ModifiedAt < cutoff).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return 0;
        }

        ctx.CampPolygonHistories.RemoveRange(rows);
        await ctx.SaveChangesAsync(ct);
        return rows.Count;
    }

    public async Task<int> DeletePolygonsForCampSeasonsAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default)
    {
        if (campSeasonIds.Count == 0)
        {
            return 0;
        }

        await using var ctx = await CreateDbContextAsync(ct);

        // Load-and-remove rather than ExecuteDelete keeps this provider-agnostic for the test suite.
        var history = await ctx.CampPolygonHistories
            .Where(h => campSeasonIds.Contains(h.CampSeasonId))
            .ToListAsync(ct);
        ctx.CampPolygonHistories.RemoveRange(history);

        var polygons = await ctx.CampPolygons
            .Where(p => campSeasonIds.Contains(p.CampSeasonId))
            .ToListAsync(ct);
        ctx.CampPolygons.RemoveRange(polygons);

        if (history.Count + polygons.Count == 0)
        {
            return 0;
        }

        await ctx.SaveChangesAsync(ct);
        return history.Count + polygons.Count;
    }

    public async Task<CityPlanningSettings?> GetSettingsAsync(CityPlanningEventKey key, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        return await FindSettingsAsync(ctx.CityPlanningSettings.AsNoTracking(), key, ct);
    }

    public async Task<Guid> MutateSettingsAsync(
        CityPlanningEventKey key,
        Action<CityPlanningSettings> mutate,
        Instant now,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var settings = await FindSettingsAsync(ctx.CityPlanningSettings, key, ct);

        if (settings is null)
        {
            settings = new CityPlanningSettings { Year = key.Year, UpdatedAt = now };
            ctx.CityPlanningSettings.Add(settings);
        }

        settings.EventSettingsId = key.EventSettingsId;
        mutate(settings);
        settings.UpdatedAt = now;
        await ctx.SaveChangesAsync(ct);
        return settings.Id;
    }

    public async Task<IReadOnlyList<(Guid Id, int Year)>> GetUnstampedSettingsAsync(CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.CityPlanningSettings.AsNoTracking()
            .Where(s => s.EventSettingsId == null)
            .Select(s => new { s.Id, s.Year })
            .ToListAsync(ct);
        return [.. rows.Select(r => (r.Id, r.Year))];
    }

    public async Task<int> StampEventIdsAsync(IReadOnlyDictionary<int, Guid> eventByYear, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var years = eventByYear.Keys.ToList();
        var rows = await ctx.CityPlanningSettings
            .Where(s => s.EventSettingsId == null && years.Contains(s.Year))
            .ToListAsync(ct);
        foreach (var row in rows) row.EventSettingsId = eventByYear[row.Year];
        await ctx.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>A stamped row wins over an unstamped one of the event's year.</summary>
    private static async Task<CityPlanningSettings?> FindSettingsAsync(
        IQueryable<CityPlanningSettings> settings, CityPlanningEventKey key, CancellationToken ct)
    {
        var rows = await settings
            .Where(s => s.EventSettingsId == key.EventSettingsId
                || (key.OwnsUnstampedRows && s.EventSettingsId == null && s.Year == key.Year))
            .ToListAsync(ct);
        return rows.Find(s => s.EventSettingsId is not null) ?? rows.FirstOrDefault();
    }
}
