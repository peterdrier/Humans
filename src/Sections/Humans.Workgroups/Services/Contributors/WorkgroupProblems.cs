using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Problems.Contracts;
using Humans.Workgroups.Domain;

namespace Humans.Workgroups.Services.Contributors;

internal sealed class WorkgroupProblems(
    ICurrentUserContext caller,
    ISystemRoleService roles,
    IWorkgroupService workgroups) : IProblemsFanout
{
    public async Task<IReadOnlyList<Problem>> GetProblemsAsync(CancellationToken ct)
    {
        if (caller.SystemName is not null || caller.UserId is not { } userId
            || !await roles.IsUserAdminAsync(userId, ct))
            return [];

        var register = await workgroups.GetRegisterAsync(ct);
        return register.Where(w => w.Status == WorkgroupStatus.Active && !w.Coordinators().Any())
            .Select(w => new Problem($"workgroups/no-coordinator/{w.Id}", "Workgroups", TileSeverity.Warning,
                $"{w.Name} has no coordinator.", w.CurrentMembers().Any() ? "Set coordinators" : "Review group",
                $"/Workgroups/{w.Slug}")).ToList();
    }
}
