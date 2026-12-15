using Humans.Notifications.Contracts;

namespace Humans.Notifications.Services;

/// <summary>
/// Every section's notification sources, collected and validated once on first use.
/// </summary>
internal sealed class NotificationSourceRegistry
{
    public NotificationSourceRegistry(IEnumerable<INotificationSourceContributor> contributors)
    {
        var sources = contributors.SelectMany(c => c.Sources).ToList();

        var invalid = sources
            .Where(s => string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > NotificationSourceDefinition.NameMaxLength)
            .Select(s => $"'{s.Name}'")
            .ToList();
        if (invalid.Count > 0)
            throw new InvalidOperationException(
                $"Notification source names must be 1 to {NotificationSourceDefinition.NameMaxLength} characters: {string.Join(", ", invalid)}.");

        var duplicates = sources
            .GroupBy(s => s.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
            throw new InvalidOperationException(
                $"Notification source names are declared more than once: {string.Join(", ", duplicates)}.");

        RetiredNames = sources.Where(s => s.Retired).Select(s => s.Name).ToList();
    }

    public IReadOnlyList<string> RetiredNames { get; }

}
