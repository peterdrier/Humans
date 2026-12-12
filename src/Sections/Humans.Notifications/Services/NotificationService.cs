using Humans.Base.Interfaces;
using Humans.Notifications.Contracts;
using Humans.Notifications.Data;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Notifications.Services;

/// <summary>Keep owner writes independent of the contributors that read live work.</summary>
internal sealed class NotificationService(INotificationRepository repo, IClock clock)
    : IApplicationService, INotificationAutoResolve, IUserMerge
{
    public Task ResolveBySourceAsync(
        Guid userId, NotificationSourceDefinition source,
        CancellationToken ct = default, string? sourceKey = null) =>
        repo.ResolveBySourceAsync(userId, source.Name, clock.GetCurrentInstant(), ct, sourceKey);

    public Task ResolveBySourceKeyAsync(
        NotificationSourceDefinition source, string sourceKey, Guid? resolvedByUserId,
        CancellationToken ct = default) =>
        repo.ResolveBySourceKeyAsync(
            source.Name, sourceKey, clock.GetCurrentInstant(), resolvedByUserId, ct);

    public Task ReassignAsync(Guid sourceUserId, Guid targetUserId, Guid actorUserId, Instant updatedAt,
        CancellationToken ct) =>
        repo.ReassignRecipientsToUserAsync(sourceUserId, targetUserId, ct);
}
