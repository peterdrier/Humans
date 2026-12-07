using System.Collections.Immutable;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Humans.Backdoor.OAuth;

/// <summary>
/// An app that may ask a person to "Sign in with Humans". Public: no secret, since it runs on people's devices. What
/// binds the id to the app is the return address, which a sign-in is only ever sent back to.
/// </summary>
internal sealed record BackdoorOAuthClient(string ClientId, string ClientName, IReadOnlyList<string> RedirectUris);

/// <summary>
/// The clients known in code. Every other client names itself by the https address of its metadata document, which
/// <see cref="BackdoorClientMetadataReader"/> reads; nobody registers one at run time.
/// </summary>
internal static class BackdoorOAuthClients
{
    /// <summary>The length of the stored client id columns.</summary>
    public const int MaxClientIdLength = 100;

    /// <summary>The id people typed into Claude before Claude sent its own address; connections made with it keep working.</summary>
    public static readonly BackdoorOAuthClient ClaudeTypedId =
        new("humans-claude", "Claude", ["https://claude.ai/api/mcp/auth_callback"]);

    public static readonly IReadOnlyList<BackdoorOAuthClient> All = [ClaudeTypedId];

    public static BackdoorOAuthClient? Find(string? clientId) =>
        All.FirstOrDefault(c => string.Equals(c.ClientId, clientId, StringComparison.Ordinal));

    /// <summary>
    /// What to call a client on screen: a known client's name, else the host of its metadata address. Never the name a
    /// metadata document gives itself, since anyone can write any name there.
    /// </summary>
    public static string DisplayName(string clientId) =>
        Find(clientId)?.ClientName
        ?? (Uri.TryCreate(clientId, UriKind.Absolute, out var uri) ? uri.Host : clientId);

    /// <summary>Authorization code with PKCE and refresh tokens; nothing else.</summary>
    public static readonly ImmutableArray<string> ClientPermissions =
    [
        OpenIddictConstants.Permissions.Endpoints.Authorization,
        OpenIddictConstants.Permissions.Endpoints.Token,
        OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
        OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
        OpenIddictConstants.Permissions.ResponseTypes.Code,
    ];

    public static readonly ImmutableArray<string> ClientRequirements = [Requirements.Features.ProofKeyForCodeExchange];
}
