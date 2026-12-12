using Humans.Base.Attributes;

namespace Humans.Camps.Services;

/// <summary>
/// The role assignment Camps makes for an actor it has already checked: the add-member-with-role flow and the dev
/// seeders. Takes the actor and checks no permission.
/// </summary>
[InternalContract]
internal interface ICampRoleAssignment : IApplicationService
{
    /// <summary>As <see cref="ICampRoleService.AssignAsync"/>, for <paramref name="actorUserId"/>.</summary>
    Task<AssignCampRoleOutcome> AssignAsync(
        Guid campSeasonId, Guid roleDefinitionId, Guid campMemberId, Guid actorUserId, CancellationToken ct = default,
        Guid? addUserId = null);
}
