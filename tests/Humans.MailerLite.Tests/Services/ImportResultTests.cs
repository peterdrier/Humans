using AwesomeAssertions;
using Humans.MailerLite.Services.Dtos;
using NodaTime;

namespace Humans.MailerLite.Tests.Services;

public class ImportResultTests
{
    private static ImportResult Sample(
        int marketingFlagsReset = 0,
        int decisionsThrottled = 0,
        Duration? elapsed = null) =>
        new(
            TotalPulled: 50,
            HumansCreated: 3,
            PrefsFlippedToOptIn: 2,
            PrefsFlippedToOptOut: 1,
            PrefsKeptByConflict: 1,
            MarketingFlagsReset: marketingFlagsReset,
            UnverifiedEmailsReplaced: 0,
            AmbiguousSkipped: 0,
            UnconfirmedSkipped: 5,
            ErasedSkipped: 0,
            VanishedBetweenPlanAndApply: 1,
            DecisionsThrottled: decisionsThrottled,
            Errors: 0,
            Elapsed: elapsed ?? Duration.FromSeconds(7));

    [HumansFact]
    public void FormatSummary_StartsWithExpectedPrefix()
    {
        var result = Sample();
        result.FormatSummary().Should().StartWith("MailerLite reconciliation:");
    }

    [HumansFact]
    public void FormatSummary_IncludesAllKeyCounters()
    {
        var result = Sample(
            marketingFlagsReset: 6,
            decisionsThrottled: 4,
            elapsed: Duration.FromSeconds(7));

        var summary = result.FormatSummary();

        summary.Should().Contain("50 pulled");
        summary.Should().Contain("3 humans created");
        summary.Should().Contain("2 flipped to opt-in");
        summary.Should().Contain("1 flipped to opt-out");
        summary.Should().Contain("6 marketing flags reset");
        summary.Should().Contain("5 unconfirmed skipped");
        summary.Should().Contain("1 vanished");
        summary.Should().Contain("4 throttled");
        summary.Should().Contain("7.0s elapsed");
        summary.Should().Contain("0 errors");
    }

    [HumansFact]
    public void FormatSummary_ContainsNoPii()
    {
        var result = Sample();
        result.FormatSummary().Should().NotContain("@");
    }
}
