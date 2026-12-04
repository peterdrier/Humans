using Humans.Base.Interfaces;
using NodaTime;
using OpenIddict.Abstractions;

namespace Humans.Backdoor.Jobs;

/// <summary>Deletes expired, spent and revoked sign-in tokens, and connections that no longer work.</summary>
internal sealed class BackdoorOAuthPruneJob(
    IOpenIddictTokenManager tokens,
    IOpenIddictAuthorizationManager connections,
    ILogger<BackdoorOAuthPruneJob> logger,
    IClock clock) : IRecurringJob
{
    /// <summary>Anything younger is kept, so a token refused a moment ago can still be looked at.</summary>
    private static readonly Duration Grace = Duration.FromDays(1);

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var threshold = (clock.GetCurrentInstant() - Grace).ToDateTimeOffset();
        var tokenCount = await tokens.PruneAsync(threshold, cancellationToken);
        var connectionCount = await connections.PruneAsync(threshold, cancellationToken);

        logger.LogInformation(
            "Sign-in prune finished; deleted {TokenCount} token(s) and {ConnectionCount} connection(s)",
            tokenCount, connectionCount);
    }
}
