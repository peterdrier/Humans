using Humans.Preapprovals.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Preapprovals.Authorization;

/// <summary>The resource is a <see cref="ProgramInfo"/>.</summary>
internal sealed class ProgramOperationRequirement : IAuthorizationRequirement
{
    /// <summary>See the program and its grants: a manager of this program, Admin, FinanceAdmin or Board.</summary>
    public static readonly ProgramOperationRequirement View = new();

    /// <summary>Issue, approve, decline, revoke, change an amount: a manager of this program, Admin or FinanceAdmin.</summary>
    public static readonly ProgramOperationRequirement Manage = new();

    /// <summary>Create or edit the program itself and its managers: Admin, FinanceAdmin.</summary>
    public static readonly ProgramOperationRequirement Administer = new();

    private ProgramOperationRequirement()
    {
    }
}

/// <summary>An adapter: the rules are <see cref="PreapprovalsCaller"/>'s.</summary>
internal sealed class ProgramAuthorizationHandler(PreapprovalsCaller caller)
    : AuthorizationHandler<ProgramOperationRequirement, ProgramInfo>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, ProgramOperationRequirement requirement, ProgramInfo resource)
    {
        var allowed = requirement == ProgramOperationRequirement.Administer ? await caller.CanAdministerAsync()
            : requirement == ProgramOperationRequirement.Manage ? await caller.CanManageAsync(resource.ManagerUserIds)
            : await caller.CanViewAsync(resource.ManagerUserIds);
        if (allowed)
            context.Succeed(requirement);
    }
}
