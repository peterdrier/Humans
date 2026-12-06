using System.Globalization;
using NodaTime;

namespace Humans.MailerLite.Services.Dtos;

internal sealed record ImportResult(
    int TotalPulled,
    int HumansCreated,
    int PrefsFlippedToOptIn,
    int PrefsFlippedToOptOut,
    int PrefsKeptByConflict,
    int MarketingFlagsReset,
    int UnverifiedEmailsReplaced,
    int AmbiguousSkipped,
    int UnconfirmedSkipped,
    int ErasedSkipped,
    int VanishedBetweenPlanAndApply,
    int DecisionsThrottled,
    int Errors,
    Duration Elapsed)
{
    public string FormatSummary() =>
        $"MailerLite reconciliation: {TotalPulled} pulled, " +
        $"{HumansCreated} humans created, " +
        $"{PrefsFlippedToOptIn} flipped to opt-in, {PrefsFlippedToOptOut} flipped to opt-out, " +
        $"{PrefsKeptByConflict} kept by conflict-rule, " +
        $"{MarketingFlagsReset} marketing flags reset, " +
        $"{UnverifiedEmailsReplaced} unverified emails replaced, " +
        $"{AmbiguousSkipped} ambiguous skipped, " +
        $"{UnconfirmedSkipped} unconfirmed skipped, " +
        $"{ErasedSkipped} erased skipped, " +
        $"{VanishedBetweenPlanAndApply} vanished, " +
        $"{DecisionsThrottled} throttled, " +
        string.Create(CultureInfo.InvariantCulture, $"{Elapsed.TotalSeconds:F1}s elapsed, {Errors} errors.");
}
