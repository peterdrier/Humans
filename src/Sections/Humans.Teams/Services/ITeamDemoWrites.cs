using Humans.Base.Attributes;
using Humans.Base.Interfaces;

namespace Humans.Teams.Services;

/// <summary>
/// The writes the demo story makes on behalf of the people in it. Takes the actor and checks no permission: only
/// code inside Teams that has already decided who acts may call it.
/// </summary>
[InternalContract]
internal interface ITeamDemoWrites : IApplicationService
{
    /// <summary>As <see cref="ITeamManagementService.AddMemberToTeamAsync"/>, for <paramref name="actorUserId"/>.</summary>
    Task<TeamJoinReviewResult> AddMemberAsync(Guid teamId, Guid targetUserId, Guid actorUserId, CancellationToken cancellationToken = default);

    /// <summary>As <see cref="ITeamManagementService.DeleteTeamAsync"/>, for <paramref name="actorUserId"/>.</summary>
    Task<TeamDeactivationResult> RetireTeamAsync(Guid teamId, Guid actorUserId, CancellationToken cancellationToken = default);
}
