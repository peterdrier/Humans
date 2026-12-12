using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;

namespace Humans.Backdoor.OAuth;

/// <summary>
/// OpenIddict's client manager, plus one rule: a desktop app's loopback return address matches whatever port it opened,
/// since the port is picked fresh each sign-in (RFC 8252 7.3). Everything else must match exactly.
/// </summary>
internal sealed class BackdoorOAuthClientManager(
    IOpenIddictApplicationCache<BackdoorOAuthClient> cache,
    ILogger<OpenIddictApplicationManager<BackdoorOAuthClient>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<BackdoorOAuthClient> store)
    : OpenIddictApplicationManager<BackdoorOAuthClient>(cache, logger, options, store)
{
    public override ValueTask<bool> ValidateRedirectUriAsync(
        BackdoorOAuthClient application, string uri, CancellationToken cancellationToken = default) =>
        new(Matches(application.RedirectUris, uri));

    internal static bool Matches(IReadOnlyList<string> registered, string requested)
    {
        if (registered.Contains(requested, StringComparer.Ordinal)) return true;
        if (!Uri.TryCreate(requested, UriKind.Absolute, out var asked) || !string.Equals(asked.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) || !asked.IsLoopback)
            return false;

        return registered.Any(r => Uri.TryCreate(r, UriKind.Absolute, out var known)
            && string.Equals(known.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
            && string.Equals(known.Host, asked.Host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(known.PathAndQuery, asked.PathAndQuery, StringComparison.Ordinal));
    }
}
