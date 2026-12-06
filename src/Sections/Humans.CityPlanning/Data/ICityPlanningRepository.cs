using Humans.Base.Interfaces.Repositories;
using Humans.CityPlanning.Domain;
using NodaTime;

namespace Humans.CityPlanning.Data;

/// <summary>
/// Reads are <c>AsNoTracking</c>. <see cref="CampPolygonHistory"/> rows are never edited; they go only through
/// <see cref="DeletePolygonsForCampSeasonsAsync"/> and the retention delete <see cref="DeleteHistoryBeforeAsync"/>.
/// </summary>
internal interface ICityPlanningRepository : IRepository
{
    /// <summary>Empty input returns an empty list.</summary>
    Task<IReadOnlyList<CampPolygon>> GetPolygonsByCampSeasonIdsAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default);

    /// <summary>The subset of the given ids that already have a polygon row.</summary>
    Task<IReadOnlyList<Guid>> GetCampSeasonIdsWithPolygonAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default);

    /// <summary>In no defined order: the controller sorts for display.</summary>
    Task<IReadOnlyList<CampPolygonHistory>> GetHistoryForCampSeasonAsync(
        Guid campSeasonId, CancellationToken ct = default);

    /// <summary>Null unless the entry belongs to <paramref name="campSeasonId"/>.</summary>
    Task<CampPolygonHistory?> GetHistoryEntryAsync(
        Guid campSeasonId, Guid historyId, CancellationToken ct = default);

    /// <summary>Upserts the polygon and appends a history row in one unit of work. Returns the polygon, detached.</summary>
    Task<CampPolygon> SavePolygonAsync(
        Guid campSeasonId,
        string geoJson,
        double areaSqm,
        Guid modifiedByUserId,
        string note,
        Instant now,
        CancellationToken ct = default);

    /// <summary>
    /// One unit of work; returns rows removed across both tables. No FK ties these rows to a season, so nothing in
    /// the database cascades when one goes.
    /// </summary>
    Task<int> DeletePolygonsForCampSeasonsAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken ct = default);

    /// <summary>History rows only: the current polygon of each season is the burn's final map and is kept.</summary>
    Task<int> DeleteHistoryBeforeAsync(Instant cutoff, CancellationToken ct = default);

    /// <summary>Detached; null when none exists. Never writes: the read path's lookup.</summary>
    Task<CityPlanningSettings?> GetSettingsAsync(CityPlanningEventKey key, CancellationToken ct = default);

    /// <summary>
    /// Creates the row (no override, no schedule) when missing, stamps the event id on an unstamped one, applies
    /// <paramref name="mutate"/>, stamps <c>UpdatedAt</c>, and saves. Returns the row's id.
    /// </summary>
    Task<Guid> MutateSettingsAsync(
        CityPlanningEventKey key,
        Action<CityPlanningSettings> mutate,
        Instant now,
        CancellationToken ct = default);

    /// <summary>Rows from before events were tracked: id and year.</summary>
    Task<IReadOnlyList<(Guid Id, int Year)>> GetUnstampedSettingsAsync(CancellationToken ct = default);

    /// <summary>Stamps each unstamped row of a listed year with that year's event; returns rows written.</summary>
    Task<int> StampEventIdsAsync(IReadOnlyDictionary<int, Guid> eventByYear, CancellationToken ct = default);
}

/// <summary>
/// An event's settings row: the one stamped with <see cref="EventSettingsId"/>, else, when
/// <see cref="OwnsUnstampedRows"/>, the unstamped row of <see cref="Year"/>.
/// </summary>
internal readonly record struct CityPlanningEventKey(Guid EventSettingsId, int Year, bool OwnsUnstampedRows);
