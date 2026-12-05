using NodaTime;

namespace Humans.Users.Domain;

/// <summary>
/// One address of an erased account, kept only as a fingerprint so imports and sign-ups never bring the person back.
/// No account id or reason: the row must not tie back to anything retained under that id.
/// </summary>
internal sealed class ErasedAddress
{
    /// <summary>SHA-256 of the normalized address (<see cref="Humans.Users.Helpers.ErasedAddressFingerprint"/>).</summary>
    public byte[] Fingerprint { get; init; } = [];

    public LocalDate ErasedOn { get; init; }
}
