namespace Humans.Finance.Models;

/// <summary>More than one binding is a collision, and the row shows it rather than picking a winner.</summary>
/// <remarks>
/// <list type="bullet">
/// <item><paramref name="Balance"/> is inverted for display (credit − debit, positive = owed to the member). Everything
/// else keeps Holded's Σdebit − Σcredit; the flip happens here and nowhere else.</item>
/// <item><paramref name="OpenDocs"/> is null (shown as "—") on unbound and colliding rows, or when Holded's document
/// list could not be read.</item>
/// <item><paramref name="PendingPayoutFileName"/>: an unbooked, unwithdrawn transfer to this account; the row is not
/// payable again until it is booked or withdrawn.</item>
/// <item><paramref name="HasDuplicateDocuments"/> is null when the check could not run.</item>
/// <item><paramref name="Match"/> is null on rows that are not a single member's account with ledger lines.</item>
/// </list>
/// </remarks>
internal sealed record CreditorAccountRowVm(
    int SupplierAccountNum,
    string Name,
    decimal? Balance,
    IReadOnlyList<CreditorBindingVm> Bindings,
    string? IbanMasked = null,
    int? OpenDocs = null,
    string? PendingPayoutFileName = null,
    bool? HasDuplicateDocuments = false,
    CreditorMatchVm? Match = null,
    string? NotPayableReason = null)
{
    /// <summary>Needs an admin to unbind all but the owner.</summary>
    public bool HasCollision => Bindings.Count > 1;

    public bool IsPayable => NotPayableReason is null;

    /// <summary>The masked IBAN keeps its first four characters, so the country survives masking.</summary>
    public string? IbanCountry => IbanMasked is { Length: >= 2 } iban ? iban[..2] : null;

    /// <summary>The country's domestic currency, informational only: the SEPA file always sends EUR.</summary>
    public string? IbanCurrency => Base.Helpers.IbanValidator.CurrencyOf(IbanMasked);

    /// <summary>Outside the EEA (or unknown), EU fee rules don't apply and the bank charges per transfer.</summary>
    public bool IbanOutsideEea => IbanCountry is not null && Base.Helpers.IbanValidator.IsEea(IbanMasked) != true;

    /// <summary>Unbound rows sort last: an admin sorting by member is looking for people, not gaps.</summary>
    public string MemberSortKey => Bindings.Count == 0
        ? "￿"
        : string.Join(", ", Bindings.Select(b => b.MemberName)).ToUpperInvariant();
}

/// <summary>A payout to the account is in a file not yet booked.</summary>
internal enum CreditorPayoutState { InFlight }

/// <summary>Where the account's IBAN is, when that costs money.</summary>
internal enum CreditorIbanZone { OutsideEea }

/// <summary>MemberName supports sorting and native confirmation prompts; visible names render UserId.
/// <paramref name="DriftedFromAccountNum"/> is the binding's stored number when the Holded contact now carries the row's
/// different one: flagged for an admin, never rebound automatically.</summary>
internal sealed record CreditorBindingVm(Guid UserId, string MemberName, string Source, int? DriftedFromAccountNum = null);

/// <summary>
/// <paramref name="Unresolved"/> is the bindings with no 400000xx. Nothing retries their resolution, so this is the
/// only place they can be bound. <paramref name="SortBy"/> is "account" (default), "name", "balance", "opendocs" or
/// "member".
/// </summary>
internal sealed record CreditorsPageVm(
    IReadOnlyList<CreditorAccountRowVm> Accounts,
    IReadOnlyList<CreditorBindingVm> Unresolved,
    string SortBy,
    string SortDir,
    SepaPayoutSettings Sepa,
    int? ReconProblems = 0,
    int ReconWarnings = 0,
    string? UnavailableReason = null)
{
    /// <summary>Null when the expense reconciliation cannot be computed (the document mirror never synced).</summary>
    public bool ReconUnavailable => ReconProblems is null;

    /// <summary>Zero means the check ran and found nothing.</summary>
    public int DuplicateFlaggedAccounts => Accounts.Count(a => a.HasDuplicateDocuments == true);

    /// <summary>Bindings whose Holded contact moved to another account since they were bound.</summary>
    public int DriftedBindings => Accounts.Sum(a => a.Bindings.Count(b => b.DriftedFromAccountNum is not null));

    /// <summary>Holded's document list was unreadable for at least one bound row.</summary>
    public bool DuplicateCheckUnavailable => Accounts.Any(a => a.HasDuplicateDocuments is null);
}

/// <summary>The failure message is admin-facing.</summary>
internal sealed record CreditorBindResult(bool Succeeded, string? ErrorMessage)
{
    public static CreditorBindResult Success { get; } = new(true, null);

    public static CreditorBindResult Failure(string message) => new(false, message);
}

/// <summary>One link-check run: bindings with a number checked, how many drifted, how many contacts were updated in
/// Holded and how many updates failed. <paramref name="SkippedReason"/> is set when nothing was checked.</summary>
internal sealed record CreditorLinkCheckResult(int Checked, int Drifted, int Updated, int Failed, string? SkippedReason = null)
{
    public static CreditorLinkCheckResult Skipped(string reason) => new(0, 0, 0, 0, reason);
}
