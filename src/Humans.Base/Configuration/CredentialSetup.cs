namespace Humans.Base.Configuration;

/// <summary>
/// How to make and install one external credential, written by the section whose client uses it and shown beside
/// its settings on the admin Configuration page. Every text member is Markdown. Settings registered with the same
/// instance are shown as one credential.
/// </summary>
public sealed class CredentialSetup
{
    /// <summary>What the operator is making, e.g. "Pleo API key".</summary>
    public required string Name { get; init; }

    /// <summary>The vendor page and the menu path to it.</summary>
    public required string CreateAt { get; init; }

    /// <summary>
    /// Every scope, permission or role the code needs, derived from the calls the client makes. Empty only when
    /// <see cref="PermissionsNote"/> says why there is nothing to pick.
    /// </summary>
    public IReadOnlyList<CredentialPermission> Permissions { get; init; } = [];

    /// <summary>What applies to the permissions as a whole, or why there are none.</summary>
    public string? PermissionsNote { get; init; }

    /// <summary>In order, vendor quirks included.</summary>
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>Which of production, QA and PR previews carry it.</summary>
    public required string Environments { get; init; }

    /// <summary>
    /// How to prove it works without waiting for a scheduled job, or a plain statement that the app has no such
    /// check.
    /// </summary>
    public required string Verify { get; init; }

    /// <summary>Vendor facts confirmed from neither the code nor the vendor's public documentation.</summary>
    public IReadOnlyList<string> Unverified { get; init; } = [];
}

/// <summary>One scope, permission or role a credential needs.</summary>
/// <param name="Name">As the vendor spells it.</param>
/// <param name="Purpose">What Humans does with it.</param>
/// <param name="IsVerified">False when the name is not confirmed from the vendor's public documentation.</param>
public sealed record CredentialPermission(string Name, string Purpose, bool IsVerified = true);
