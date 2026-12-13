
using Humans.Base.Interfaces;

namespace Humans.Camps.Contracts;

public interface ICampService : IApplicationService
{
    /// <summary>
    /// Confirmed declarations the signed-in caller can see, by human. Defaults to the active event.
    /// Use for displays only. Omission does not establish that someone is camping independently.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, CampingInfo>> GetVisibleCampingAsync(
        Guid? eventSettingsId = null, CancellationToken ct = default);

    Task<IReadOnlyList<CampInfo>> GetCampsForYearAsync(int year, CancellationToken cancellationToken = default);

    /// <summary>Camps with a season for the event, each carrying only that season.</summary>
    Task<IReadOnlyList<CampInfo>> GetCampsForEventAsync(Guid eventSettingsId, CancellationToken cancellationToken = default);
    Task<CampInfo?> GetCampBySlugAsync(string slug, CancellationToken cancellationToken = default);

    Task<CampInfo?> GetCampByIdAsync(Guid campId, CancellationToken cancellationToken = default);
    Task<CampSeasonInfo?> GetCampSeasonByIdAsync(Guid campSeasonId, CancellationToken cancellationToken = default);
    Task<CampSettingsInfo> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CampSearchHit>> SearchAsync(string query, int max, CancellationToken cancellationToken = default);

    /// <summary>
    /// The active event's season only, never an earlier one. <see cref="CampUserInfo.Season"/> is null and
    /// <see cref="CampUserInfo.Roles"/> empty when the user is not an Active member of any camp for that event.
    /// </summary>
    Task<CampUserInfo> GetCampUserInfoAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>One visible declaration. A null camp id means free camping.</summary>
public sealed record CampingInfo(Guid? CampId, string? CampName, IReadOnlyList<(string Name, int SortOrder)> Roles);
