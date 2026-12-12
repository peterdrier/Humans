using Humans.Onboarding.Contracts;

namespace Humans.Users.Contracts;

/// <summary>The state machine for already-onboarded humans, beside the intake funnel and the deletion cascade.</summary>
/// <remarks>Reads and state writes honor caller cancellation. After a successful write, notification work finishes independently.</remarks>
public interface IHumanLifecycleService
{
    /// <summary>
    /// Sets <c>AdminSuspended</c>, records the audit metadata, sends an <c>AccessSuspended</c> notification and
    /// counts it in <c>members_suspended{source="admin"}</c>. For a Users Admin.
    /// </summary>
    Task<OnboardingResult> SuspendAsync(
        Guid userId, string? notes, CancellationToken ct = default);

    /// <summary>Also resolves open <c>AccessSuspended</c> notifications. For a Users Admin.</summary>
    Task<OnboardingResult> UnsuspendAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>After a consent-suspended human completes all required consents. No-op for <c>AdminSuspended</c>.</summary>
    Task<OnboardingResult> RestoreConsentSuspensionAsync(
        Guid userId, CancellationToken ct = default);
}
