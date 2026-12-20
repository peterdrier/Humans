using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Finance.Models;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>/Finance/ToDo, composed from the reads behind /Finance, Pleo reconcile, Supplier recon and Creditors.
/// Mirrors only, nothing written.</summary>
internal sealed class FinanceTodoService(
    IOrgTimeZone orgTimeZone,
    IClock clock,
    FinanceOverviewService overview,
    PleoBooking pleo,
    IFinanceService finance) : IApplicationService
{
    /// <summary><paramref name="year"/> defaults to this year in the org zone.</summary>
    public async Task<FinanceTodoVm> GetAsync(int? year, CancellationToken ct = default)
    {
        var today = clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date;
        var y = year ?? today.Year;
        var ledger = await overview.GetCashAccountsAsync(ct);
        var pleoRecon = await pleo.GetReconcileAsync(ct);
        var suppliers = await overview.GetSupplierReconAsync(y, ct);
        var (creditors, _, creditorsUnavailable) = await finance.ListCreditorAccountsAsync(ct);
        return FinanceTodo.Build(y, today, new FinanceTodoSources(
            ledger, pleoRecon, suppliers, creditors, creditorsUnavailable,
            [], "not read by this page yet"));
    }
}
