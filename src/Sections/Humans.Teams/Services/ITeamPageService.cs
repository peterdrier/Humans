using Humans.Google.Contracts;
using Humans.Base.Interfaces;
using Humans.Teams.Contracts;
using Humans.Base.Enums;
using NodaTime;

namespace Humans.Teams.Services;

internal sealed record TeamDirectorySummary(
    Guid Id,
    string Name,
    string? Description,
    string Slug,
    int MemberCount,
    bool IsSystemTeam,
    bool IsHidden,
    bool RequiresApproval,
    bool IsCurrentUserMember,
    bool IsCurrentUserCoordinator,
    string? ParentTeamName,
    string? ParentTeamSlug)
{
    public string SortKey => ParentTeamName is not null ? $"{ParentTeamName} - {Name}" : Name;
}

internal sealed record TeamDirectoryResult(
    bool IsAuthenticated,
    bool CanCreateTeam,
    IReadOnlyList<TeamDirectorySummary> MyTeams,
    IReadOnlyList<TeamDirectorySummary> Departments,
    IReadOnlyList<TeamDirectorySummary> SystemTeams,
    IReadOnlyList<TeamDirectorySummary> HiddenTeams);

internal sealed record TeamRosterSlotSummary(
    string TeamName,
    string TeamSlug,
    string RoleName,
    string? RoleDescription,
    Guid RoleDefinitionId,
    int SlotNumber,
    string Priority,
    string Period,
    bool IsFilled,
    Guid? AssignedUserId,
    bool IsPublic);

internal sealed record MyTeamMembershipSummary(
    string TeamName,
    string TeamSlug,
    bool IsSystemTeam,
    TeamMemberRole Role,
    Instant JoinedAt,
    bool CanLeave,
    int PendingRequestCount);

internal sealed record TeamPageMemberSummary(
    Guid UserId,
    string DisplayName,
    TeamMemberRole Role);

internal sealed record TeamPageResourceSummary(
    string Name,
    string Url,
    GoogleResourceType ResourceType,
    Instant ProvisionedAt);

internal sealed record TeamPageTeamLink(Guid Id, string Name, string Slug);

/// <summary>
/// A child-team coordinator, or a member not already directly in the department. <see cref="RoleTitle"/> is set for
/// coordinators only.
/// </summary>
internal sealed record TeamPageChildTeamMemberSummary(
    Guid UserId,
    string ChildTeamName,
    string? RoleTitle);

internal sealed record TeamPageTeamSummary(
    Guid Id,
    string DisplayName,
    string? Description,
    string Slug,
    bool IsActive,
    bool RequiresApproval,
    bool IsSystemTeam,
    SystemTeamType SystemTeamType,
    Instant CreatedAt,
    bool ShowCoordinatorsOnPublicPage,
    string? PageContent,
    List<CallToAction> CallsToAction,
    Instant? PageContentUpdatedAt,
    Guid? PageContentUpdatedByUserId,
    TeamPageTeamLink? ParentTeam);

internal sealed record TeamPageDetailResult(
    TeamPageTeamSummary Team,
    IReadOnlyList<TeamPageMemberSummary> Members,
    IReadOnlyList<TeamPageTeamLink> ChildTeams,
    IReadOnlyList<TeamRoleDefinitionSnapshot> RoleDefinitions,
    IReadOnlyList<TeamPageResourceSummary> Resources,
    bool IsAuthenticated,
    bool IsCurrentUserMember,
    bool IsCurrentUserCoordinator,
    bool CanCurrentUserJoin,
    bool CanCurrentUserLeave,
    bool CanCurrentUserManage,
    bool CanCurrentUserEditTeam,
    Guid? CurrentUserPendingRequestId,
    int PendingRequestCount,
    IReadOnlyList<TeamPageChildTeamMemberSummary> SubteamLeads,
    IReadOnlyList<TeamPageChildTeamMemberSummary> SubteamMembers);

internal interface ITeamPageService : IApplicationService
{
    /// <summary>As the caller sees it; a signed-in person without a profile sees the public directory.</summary>
    Task<TeamDirectoryResult> GetTeamDirectoryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Global team search. A pasted id of a hidden team resolves only for Admin, Board and TeamsAdmin.
    /// </summary>
    Task<IReadOnlyList<TeamSearchHit>> SearchAsync(string query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamRosterSlotSummary>> GetRosterAsync(
        string? priority,
        string? status,
        string? period,
        CancellationToken cancellationToken = default);

    /// <summary>The caller's teams, with the pending requests they may act on.</summary>
    Task<IReadOnlyList<MyTeamMembershipSummary>> GetMyTeamMembershipsAsync(CancellationToken cancellationToken = default);

    /// <summary>As the caller sees it, as <see cref="GetTeamDirectoryAsync"/> does.</summary>
    Task<TeamPageDetailResult?> GetTeamPageDetailAsync(string slug, CancellationToken cancellationToken = default);
}
