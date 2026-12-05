using NodaTime;

namespace Humans.Users.Models;

internal sealed record ErasedAddressesViewModel(IReadOnlyList<ErasedAddressRow> Rows, ErasedAddressCheck? Check);

internal sealed record ErasedAddressRow(string Fingerprint, LocalDate ErasedOn);

/// <summary><paramref name="ErasedOn"/> is null when the address is not on the list.</summary>
internal sealed record ErasedAddressCheck(string Email, LocalDate? ErasedOn);
