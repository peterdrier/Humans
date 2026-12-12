using Humans.Base.Interfaces;
using Humans.Finance.Services;

namespace Humans.Finance.Jobs;

/// <summary>After Holded's nightly sync. Without <c>HOLDED_API_KEY_V2</c> (previews, local dev) it checks nothing.</summary>
internal sealed class CreditorLinkCheckJob(
    IFinanceAdminService finance,
    ILogger<CreditorLinkCheckJob> logger) : IRecurringJob
{
    internal const string JobId = "finance-creditor-link-check";

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var result = await finance.CheckCreditorLinksAsync(cancellationToken);
        if (result.SkippedReason is { } reason)
            logger.LogWarning("Creditor link check: nothing checked — {Reason}", reason);
    }
}
