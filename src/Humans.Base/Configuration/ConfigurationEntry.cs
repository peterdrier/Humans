namespace Humans.Base.Configuration;

/// <summary>
/// Metadata about a configuration setting, auto-registered when accessed via extension methods.
/// </summary>
public sealed class ConfigurationEntry
{
    internal const string EnvironmentVariableSuffix = " (env)";

    /// <summary>Display section (e.g., "Email", "Google Workspace").</summary>
    public required string Section { get; init; }

    /// <summary>Configuration key (e.g., "Email:SmtpHost").</summary>
    public required string Key { get; init; }

    /// <summary>Whether the setting contains sensitive data (secrets, passwords, tokens).</summary>
    public required bool IsSensitive { get; init; }

    /// <summary>Three-tier importance classification.</summary>
    public required ConfigurationImportance Importance { get; init; }

    /// <summary>Whether the setting resolved to a non-empty value at access time.</summary>
    public bool IsSet { get; set; }

    /// <summary>The resolved value. Stored for all settings; display layer handles masking.</summary>
    public string? Value { get; set; }

    /// <summary>How to make this credential. Null for a setting that is not one.</summary>
    public CredentialSetup? Setup { get; set; }

    /// <summary>The environment variable that sets this key: <c>Section__Key</c>, or the bare name of an env-only setting.</summary>
    public string EnvironmentVariable => Key.EndsWith(EnvironmentVariableSuffix, StringComparison.Ordinal)
        ? Key[..^EnvironmentVariableSuffix.Length]
        : Key.Replace(":", "__", StringComparison.Ordinal);
}
