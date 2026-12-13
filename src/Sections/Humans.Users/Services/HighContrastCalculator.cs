using Humans.Users.Contracts;

namespace Humans.Users.Services;

internal static class HighContrastCalculator
{
    public static HighContrastCount Count(IReadOnlyCollection<UserInfo> snapshot)
    {
        var counted = snapshot.Where(u =>
            u.State == UserState.Active && u.Profile is not null && u.DeletionRequestedAt is null).ToList();
        return new HighContrastCount(
            On: counted.Count(u => u.HighContrast == true),
            Off: counted.Count(u => u.HighContrast == false),
            Device: counted.Count(u => u.HighContrast is null));
    }
}

/// <summary>Members who chose high contrast, chose it off, or left it to their device.</summary>
internal sealed record HighContrastCount(int On, int Off, int Device);
