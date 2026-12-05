using System.Security.Cryptography;
using System.Text;
using Humans.Base.Constants;
using Humans.Base.Helpers;

namespace Humans.Users.Helpers;

/// <summary>The one place an address becomes an erased-list fingerprint, both when recording and when checking.</summary>
internal static class ErasedAddressFingerprint
{
    // Keeps the fingerprints out of public tables of plain-hashed emails. Changing it orphans every stored row.
    private const string Prefix = "humans-erased-address:";

    /// <summary>
    /// Trimmed and lowercased; for Gmail also googlemail → gmail, no dots and no +tag. Other domains keep their +tag,
    /// which can be a different mailbox there.
    /// </summary>
    public static string Normalize(string email) =>
        EmailNormalization.CanonicalizeGmailAlias(EmailNormalization.NormalizeForComparison(email.Trim()));

    public static byte[] Compute(string email) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(Prefix + Normalize(email)));

    /// <summary>
    /// The association's own mailboxes are reissued, and the .local tombstone and merge addresses are not real.
    /// </summary>
    public static bool IsRecordable(string? email) =>
        !string.IsNullOrWhiteSpace(email)
        && email.Contains('@', StringComparison.Ordinal)
        && !Normalize(email).EndsWith("@" + DomainConstants.GoogleGroupDomain, StringComparison.Ordinal)
        && !Normalize(email).EndsWith(".local", StringComparison.Ordinal);
}
