namespace Humans.Gdpr.Contracts;

/// <summary>
/// How long a requested account deletion waits before the erasure runs. The one place this number lives:
/// code, copy and docs refer here.
/// </summary>
public static class DeletionGracePeriod
{
    /// <summary>Kept well inside GDPR's one-month limit for acting on an erasure request.</summary>
    public const int Days = 21;
}
