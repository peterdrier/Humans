using Humans.Base.Interfaces;
using Humans.Notifications.Contracts;

namespace Humans.Notifications.Services;

/// <summary>
/// Collects every section's meters for the signed-in caller. Each count and its caching stay with the owning section.
/// </summary>
internal sealed class NotificationMeterProvider(
    IEnumerable<INotificationMeterContributor> contributors,
    NotificationsCaller caller,
    ILogger<NotificationMeterProvider> logger) : IOrchestrator
{
    private Guid? _viewer;
    private IReadOnlyList<NotificationMeter>? _meters;

    public bool Incomplete { get; private set; }

    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(CancellationToken cancellationToken = default)
    {
        if (await caller.GetUserIdAsync(cancellationToken) is not { } id)
            return [];

        if (_viewer == id && _meters is not null) return _meters;

        Incomplete = false;
        var meters = new List<NotificationMeter>();
        foreach (var contributor in contributors)
        {
            try
            {
                var contributed = await contributor.GetMetersAsync(id, cancellationToken);
                var rows = contributed.Where(m => m.Count > 0).ToList();
                if (rows.Any(m => !IsLocal(m.ActionUrl)))
                {
                    Incomplete = true;
                    logger.LogWarning("Invalid work link from {Contributor}", contributor.GetType().Name);
                }
                meters.AddRange(rows.Where(m => IsLocal(m.ActionUrl)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                Incomplete = true;
                logger.LogError(ex, "Notification meter contributor {Contributor} failed for user {UserId}; its meters are skipped",
                    contributor.GetType().Name, id);
            }
        }

        _viewer = id;
        _meters = meters;
        return meters;
    }

    internal static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || url[1] is not ('/' or '\\')) &&
        !url.Any(char.IsControl);
}
