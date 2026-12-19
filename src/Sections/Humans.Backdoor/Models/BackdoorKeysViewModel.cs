using Humans.Backdoor.Services;

namespace Humans.Backdoor.Models;

/// <summary>What a key's status column shows.</summary>
internal enum BackdoorKeyState { Active, Disabled, Expired, Revoked }

internal sealed class BackdoorKeysViewModel
{
    /// <summary>Every key for Admin and Board; only the viewer's own for anyone else.</summary>
    public IReadOnlyList<BackdoorKeyRow> Keys { get; init; } = [];

    /// <summary>Who an Admin may create a key for. Empty for anyone else, who only makes their own.</summary>
    public IReadOnlyList<BackdoorKeyCandidate> EligibleUsers { get; init; } = [];

    /// <summary>Shown once: survives exactly one redirect, in TempData. Null on a plain page load.</summary>
    public string? NewPlaintextKey { get; init; }

    public int ShortKeyLifetimeDays { get; init; }

    /// <summary>False for a member who may only connect through "Sign in with Humans": no key form or list.</summary>
    public bool ShowsKeys { get; init; }

    /// <summary>Admin and Board read every key, so the list names each owner.</summary>
    public bool ShowsOwners { get; init; }

    /// <summary>Working "Sign in with Humans" connections, scoped like <see cref="Keys"/>.</summary>
    public IReadOnlyList<BackdoorConnectionRow> Connections { get; init; } = [];

    /// <summary>The address a person types into Claude's connector dialog.</summary>
    public string McpAddress { get; init; } = string.Empty;
}

internal sealed record BackdoorKeyCandidate(Guid UserId, string DisplayName);
