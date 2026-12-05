using NodaTime;

namespace Humans.Tickets.Services.Dtos;

internal sealed record AttendeeImportResult(
    int TotalAttempted,
    int UsersCreated,
    int AttachedToExistingVerified,
    int UnverifiedRowsDeletedAndUserCreated,
    int AmbiguousSkipped,
    int NoEmailSkipped,
    int ErasedSkipped,
    int VanishedBetweenPlanAndApply,
    int Errors,
    Duration Elapsed)
{
    public string FormatSummary() =>
        $"attempted={TotalAttempted}, created={UsersCreated}, attached={AttachedToExistingVerified}, " +
        $"unverified-replaced={UnverifiedRowsDeletedAndUserCreated}, ambiguous={AmbiguousSkipped}, " +
        $"no-email={NoEmailSkipped}, erased={ErasedSkipped}, vanished={VanishedBetweenPlanAndApply}, errors={Errors}, " +
        $"elapsed={(long)Elapsed.TotalMilliseconds}ms";
}
