using Humans.Permissions.Contracts;
using Microsoft.Extensions.Hosting;

namespace Humans.Permissions.Services;

/// <summary>
/// Checks the owner kinds once at startup: a hosted service only so the host builds it on boot, and a bad or
/// duplicate kind fails the start instead of a permission check picking one of two kinds silently.
/// </summary>
internal sealed class OwnerKindCheck : IHostedService
{
    /// <summary>Matches the owner kind columns where owners are stored (Roles' <c>OwnerKind</c>).</summary>
    internal const int KindMaxLength = 50;

    public OwnerKindCheck(IEnumerable<IOwnerKind> ownerKinds) => Validate(ownerKinds.Select(k => k.Kind));

    internal static void Validate(IEnumerable<string> kinds)
    {
        var list = kinds.ToList();

        var invalid = list
            .Where(k => k.Length is 0 or > KindMaxLength || !k.All(char.IsAsciiLetterOrDigit))
            .Select(k => $"'{k}'")
            .ToList();
        if (invalid.Count > 0)
            throw new InvalidOperationException(
                $"Owner kinds must be 1 to {KindMaxLength} letters or digits: {string.Join(", ", invalid)}.");

        var duplicates = list
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
            throw new InvalidOperationException(
                $"Owner kinds are registered more than once (ignoring case): {string.Join(", ", duplicates)}.");
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
