using Humans.Base.Interfaces.Repositories;
using Humans.Finance.Contracts;
using Humans.Finance.Domain;
using Humans.Finance.Models;
using NodaTime;

namespace Humans.Finance.Data;

internal interface IFinanceRepository : IRepository
{
    Task<IReadOnlyList<HoldedCategoryMap>> GetCategoryMapAsync(CancellationToken ct = default);
    Task AddCategoryMapAsync(HoldedCategoryMap row, CancellationToken ct = default);

    Task<IReadOnlyList<HoldedManagedAccount>> GetManagedAccountsAsync(CancellationToken ct = default);

    /// <summary>Keyed on the account number, which is how Holded and every caller identify it.</summary>
    Task UpsertManagedAccountAsync(HoldedManagedAccount row, CancellationToken ct = default);

    Task<HoldedCreditorContact?> GetCreditorContactByUserAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<HoldedCreditorContact>> GetCreditorContactsAsync(CancellationToken ct = default);
    /// <summary>Inserts or updates in place. False only when a concurrent insert won the member's unique slot; nothing
    /// was written and the caller re-reads to adopt the winner.</summary>
    Task<bool> UpsertCreditorContactAsync(HoldedCreditorContact row, Instant now, CancellationToken ct = default);

    /// <summary>Never touches an existing binding. False when the member already has one; the caller re-reads to adopt
    /// it.</summary>
    Task<bool> TryInsertCreditorContactAsync(HoldedCreditorContact row, CancellationToken ct = default);

    /// <summary>Rekeys <paramref name="fromUserId"/>'s binding to <paramref name="toUserId"/> in one save. Null, with
    /// nothing written, when the source has none or the target already has its own.</summary>
    Task<HoldedCreditorContact?> MoveCreditorContactAsync(
        Guid fromUserId, Guid toUserId, Instant now, CancellationToken ct = default);

    /// <summary>Null when there was none.</summary>
    Task<HoldedCreditorContact?> DeleteCreditorContactAsync(Guid userId, CancellationToken ct = default);

    /// <summary>One save: a file without its rows, or the reverse, is never a valid state.</summary>
    Task AddSepaPayoutAsync(
        SepaPayoutFile file, IReadOnlyList<SepaPayoutTransfer> transfers, CancellationToken ct = default);

    /// <summary>Oldest first.</summary>
    Task<IReadOnlyList<SepaPayoutExportRow>> GetSepaPayoutsForUserAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>Unordered, without the file's XML.</summary>
    Task<IReadOnlyList<SepaPayoutTransferRow>> GetSepaPayoutTransferRowsAsync(
        CancellationToken ct = default);

    Task<SepaPayoutTransfer?> GetSepaTransferAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>A null actor is the sweep. The payment ids are comma-joined; null when it posted none.</summary>
    Task SaveSepaTransferBookingAsync(
        Guid transferId, Instant bookedAt, Guid? bookedByUserId,
        string bankMovementId, Instant? reconciledAt, string? holdedPaymentRefs,
        CancellationToken ct = default);

    /// <summary>For a run that posted payments and stopped short of booking, so a retry refuses. Touches nothing
    /// else.</summary>
    Task SaveSepaTransferPaymentRefsAsync(
        Guid transferId, string holdedPaymentRefs, CancellationToken ct = default);

    /// <summary>One save for all of them, so a cancelled file is never left half withdrawn. The service has already
    /// checked every row is unbooked.</summary>
    Task SaveSepaTransfersWithdrawnAsync(
        IReadOnlyCollection<Guid> transferIds, Instant withdrawnAt, Guid withdrawnByUserId, CancellationToken ct = default);

    /// <summary>A reconcile that succeeded on a later pass; the booking is untouched.</summary>
    Task MarkSepaTransferReconciledAsync(
        Guid transferId, Instant reconciledAt, CancellationToken ct = default);

    /// <summary>Ledger account number → Stripe <c>acct_…</c> id.</summary>
    Task<IReadOnlyDictionary<int, string>> GetStripeLedgerLinksAsync(CancellationToken ct = default);

    /// <summary>One save: the stored links become exactly <paramref name="links"/>.</summary>
    Task ReplaceStripeLedgerLinksAsync(IReadOnlyDictionary<int, string> links, CancellationToken ct = default);

    /// <summary>The settings row, or defaults (all unset) before the first save.</summary>
    Task<FinanceSettings> GetSettingsAsync(CancellationToken ct = default);

    Task SaveSettingsAsync(FinanceSettings settings, CancellationToken ct = default);

    Task<IReadOnlySet<string>> GetPleoBookingClaimsAsync(CancellationToken ct = default);

    /// <summary>False, nothing written, when the entry is already claimed.</summary>
    Task<bool> TryClaimPleoBookingAsync(string pleoEntryId, Instant at, CancellationToken ct = default);

    /// <summary>For a create Holded refused outright: nothing was created, so the entry may be tried again.</summary>
    Task ReleasePleoBookingClaimAsync(string pleoEntryId, CancellationToken ct = default);

    Task<IReadOnlyList<PleoReceiptUpload>> GetPleoReceiptUploadsAsync(CancellationToken ct = default);

    Task AddPleoReceiptUploadAsync(PleoReceiptUpload row, CancellationToken ct = default);

    /// <summary>Not done, unordered.</summary>
    Task<IReadOnlyList<ManualTodoItem>> GetOpenManualTodoItemsAsync(CancellationToken ct = default);

    Task AddManualTodoItemAsync(ManualTodoItem row, CancellationToken ct = default);

    /// <summary>False, nothing written, when the item is unknown or already done.</summary>
    Task<bool> MarkManualTodoItemDoneAsync(Guid id, Instant doneAt, CancellationToken ct = default);

    /// <summary>The days of <paramref name="year"/>, unordered.</summary>
    Task<IReadOnlyList<DailyAccountDifference>> GetDailyAccountDifferencesAsync(int year, CancellationToken ct = default);

    /// <summary>Keyed on the date: a second write for the same day replaces the first.</summary>
    Task UpsertDailyAccountDifferenceAsync(DailyAccountDifference row, CancellationToken ct = default);
}
