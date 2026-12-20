using System.Globalization;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Base.Helpers;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Domain;
using Humans.Finance.Models;
using Humans.Store.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>/Finance/ToDo, composed from the reads behind /Finance, Pleo reconcile, Supplier recon, Creditors and
/// Store's camp invoicing. Mirrors only; the one thing it writes is its own list of manual items and the daily
/// difference behind the chart.</summary>
internal sealed class FinanceTodoService(
    IOrgTimeZone orgTimeZone,
    IClock clock,
    FinanceOverviewService overview,
    PleoBooking pleo,
    IFinanceService finance,
    IStoreAccountingRead store,
    IFinanceRepository repo,
    IAuditLogService audit,
    FinanceCaller financeCaller) : IApplicationService
{
    internal const int MaxItemText = 200;
    private const string AuditSubjectType = "FinanceManualTodoItem";

    private LocalDate Today => clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date;

    /// <summary><paramref name="year"/> defaults to this year in the org zone.</summary>
    public async Task<FinanceTodoVm> GetAsync(int? year, CancellationToken ct = default)
    {
        var today = Today;
        var y = year ?? today.Year;
        var ledger = await overview.GetCashAccountsAsync(ct);
        var pleoRecon = await pleo.GetReconcileAsync(ct);
        var suppliers = await overview.GetSupplierReconAsync(y, ct);
        var (creditors, _, creditorsUnavailable) = await finance.ListCreditorAccountsAsync(ct);
        var (camps, campsUnavailable) = await CampsAsync(y, ct);
        return FinanceTodo.Build(y, today, orgTimeZone.Zone, new FinanceTodoSources(
            ledger, pleoRecon, suppliers, creditors, creditorsUnavailable, camps, campsUnavailable,
            await GetManualItemsAsync(ct), await GetDailyDifferencesAsync(y, ct)));
    }

    /// <summary>Store shows camp orders to its own admins and Finance Admin only, so a Board reader gets the reason
    /// instead.</summary>
    private async Task<(IReadOnlyList<AccountingCampInvoicingDto> Camps, string? Unavailable)> CampsAsync(
        int year, CancellationToken ct)
    {
        try
        {
            return (await store.GetCampInvoicingAsync(year, ct), null);
        }
        catch (AccessDeniedException)
        {
            return ([], "Only Admin, Store Admin and Finance Admin can read camp orders");
        }
    }

    /// <summary>Open items, oldest first.</summary>
    public async Task<IReadOnlyList<ManualTodoItemVm>> GetManualItemsAsync(CancellationToken ct = default) =>
        [.. (await repo.GetOpenManualTodoItemsAsync(ct)).OrderBy(i => i.CreatedAt)
            .Select(i => new ManualTodoItemVm(i.Id, i.Text, i.Amount, i.CreatedAt))];

    /// <summary>Null on success, else why the item was refused.</summary>
    public async Task<string?> AddManualItemAsync(string text, decimal? amount, CancellationToken ct = default)
    {
        var actorUserId = await financeCaller.RequireFinanceAdminAsync(ct);
        text = text.Trim();
        if (text.Length == 0) return "Write what is still open.";
        if (text.Length > MaxItemText)
            return $"Keep the item to {MaxItemText.ToString(CultureInfo.InvariantCulture)} characters; it has {text.Length.ToString(CultureInfo.InvariantCulture)}.";

        var row = new ManualTodoItem
        {
            Id = Guid.NewGuid(),
            Text = text,
            Amount = amount,
            CreatedAt = clock.GetCurrentInstant(),
        };
        await repo.AddManualTodoItemAsync(row, ct);
        await audit.LogAsync(FinanceAuditActions.FinanceManualTodoItemAdded, AuditSubjectType, row.Id,
            Describe("To-do item added", row), actorUserId);
        return null;
    }

    /// <summary>False when the item is unknown or already done.</summary>
    public async Task<bool> MarkManualItemDoneAsync(Guid id, CancellationToken ct = default)
    {
        var actorUserId = await financeCaller.RequireFinanceAdminAsync(ct);
        var item = (await repo.GetOpenManualTodoItemsAsync(ct)).FirstOrDefault(i => i.Id == id);
        if (item is null || !await repo.MarkManualTodoItemDoneAsync(id, clock.GetCurrentInstant(), ct)) return false;
        await audit.LogAsync(FinanceAuditActions.FinanceManualTodoItemDone, AuditSubjectType, id,
            Describe("To-do item marked done", item), actorUserId);
        return true;
    }

    /// <summary>The text is typed freely, so an IBAN in it is masked.</summary>
    private static string Describe(string what, ManualTodoItem item)
    {
        var text = IbanFormatter.MaskAllIn(item.Text);
        return item.Amount is { } amount ? $"{what}: {text}, {amount.ToEuro()}" : $"{what}: {text}";
    }

    /// <summary>The stored days of <paramref name="year"/>, by date.</summary>
    public async Task<IReadOnlyList<DailyAccountDifferenceVm>> GetDailyDifferencesAsync(
        int year, CancellationToken ct = default) =>
        [.. (await repo.GetDailyAccountDifferencesAsync(year, ct)).OrderBy(d => d.Date)
            .Select(d => new DailyAccountDifferenceVm(d.Date, d.Difference))];

    /// <summary>Stores today's difference, replacing one already stored for the day. Null, nothing written, when no
    /// cash account has a known source balance.</summary>
    public async Task<decimal?> RecordDailyDifferenceAsync(CancellationToken ct = default)
    {
        if (FinanceTodo.Difference(await overview.GetCashAccountsAsync(ct)) is not { } difference) return null;
        var now = clock.GetCurrentInstant();
        await repo.UpsertDailyAccountDifferenceAsync(new DailyAccountDifference
        {
            Date = now.InZone(orgTimeZone.Zone).Date,
            Difference = difference,
            RecordedAt = now,
        }, ct);
        return difference;
    }
}
