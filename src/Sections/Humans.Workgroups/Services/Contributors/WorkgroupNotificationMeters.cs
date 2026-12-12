using Humans.Auth.Contracts;
using Humans.Notifications.Contracts;
using Humans.Workgroups.Domain;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Workgroups.Services.Contributors;

internal sealed class WorkgroupNotificationMeters(
    IWorkgroupService workgroups,
    ISystemRoleService roles,
    IStringLocalizer<WorkgroupsResource> localizer,
    IClock clock) : INotificationMeterContributor
{
    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(Guid viewerId, CancellationToken ct = default)
    {
        var board = await roles.IsUserBoardMemberAsync(viewerId, ct);
        var register = board
            ? await workgroups.GetRegisterAsync(ct)
            : await workgroups.GetForMemberAsync(viewerId, ct);
        var now = clock.GetCurrentInstant();
        var meters = new List<NotificationMeter>();
        foreach (var group in register)
        {
            var url = $"/Workgroups/{group.Slug}";
            if (board)
            {
                if (group.Status is WorkgroupStatus.Applied or WorkgroupStatus.Referred)
                    meters.Add(new NotificationMeter
                    {
                        Title = localizer["Workgroups_Meter_Registration", group.Name],
                        Count = 1,
                        ActionUrl = "/Workgroups/Admin",
                        Audience = localizer["Workgroups_Meter_Board"],
                        Priority = group.IsRegistrationOverdue(now) ? 10 : 6,
                    });
                var awaiting = group.AwaitingDisposition().Count();
                if (awaiting > 0)
                    meters.Add(new NotificationMeter
                    {
                        Title = localizer["Workgroups_Meter_Documents", group.Name],
                        Count = awaiting,
                        ActionUrl = "/Workgroups/Admin",
                        Audience = localizer["Workgroups_Meter_Board"],
                        Priority = group.HasOverdueDisposition(now) ? 10 : 6,
                    });
            }
            if (!group.AcceptsMemberWork() || !group.IsCoordinator(viewerId)) continue;
            var pending = group.PendingMembers().Count();
            if (pending > 0)
                meters.Add(new NotificationMeter
                {
                    Title = localizer["Workgroups_Todo_MembershipRequests_Description", group.Name, pending],
                    Count = pending,
                    ActionUrl = url,
                    Audience = localizer["Workgroups_Meter_Coordinator"],
                    Priority = 6,
                });
            if (group.IsUpdateDue(now))
                meters.Add(new NotificationMeter
                {
                    Title = localizer["Workgroups_Todo_UpdateDue_Description", group.Name],
                    Count = 1,
                    ActionUrl = url,
                    Audience = localizer["Workgroups_Meter_Coordinator"],
                    Priority = 4,
                });
        }
        return meters;
    }
}
