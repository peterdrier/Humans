using System.ComponentModel;
using System.Globalization;
using Humans.Base.Extensions;
using Humans.Base.Helpers;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Store.Contracts;
using Humans.Store.Domain;
using Humans.Store.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Humans.Store.Mcp;

/// <summary>
/// Each camp order's money and where its invoice stands, from the order page and the summary in one table, so the
/// finance agent can reconcile the Store. Read only; issuing and booking stay on the order page.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FinancePolicies.Manage)]
internal sealed class StoreCampsTool(InvoiceService invoices, Service orders, IOrgTimeZone orgTimeZone)
{
    private const string Ready = "ready";
    private const string NotReady = "not ready";
    private const string Invoiced = "invoiced";

    [McpServerTool(Name = "store_camps", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Camp orders of a year: total, payments by method, balance, why not invoiceable yet, or the invoice and its booking.")]
    public async Task<StoreCampList> ListAsync(
        [Description("Default: the current event year.")] int? year = null,
        [Description("ready, not_ready or invoiced. Default: all.")] string? status = null,
        CancellationToken ct = default)
    {
        var wanted = status is null ? null : ParseStatus(status);
        var selectedYear = year ?? orders.GetCurrentEventYear();
        var shown = (await invoices.GetCampInvoicingAsync(selectedYear, ct))
            .Where(c => wanted is null || string.Equals(StatusOf(c), wanted, StringComparison.Ordinal))
            .OrderBy(c => c.Camp, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.OrderId)
            .ToList();
        return new StoreCampList(selectedYear, [.. shown.Select(Row), Totals(shown)]);
    }

    private static string ParseStatus(string status) => status.ToLowerInvariant() switch
    {
        "ready" => Ready,
        "not_ready" => NotReady,
        "invoiced" => Invoiced,
        _ => throw new McpException("status must be ready, not_ready or invoiced."),
    };

    private StoreCampRow Row(InvoiceService.CampInvoicing c) => new(
        IbanFormatter.MaskAllIn(c.Camp), c.OrderId,
        Money(c.Total), Money(c.Card), Money(c.Bank), Money(c.Other), Money(c.Refunded), Money(c.Returned),
        Money(c.WrittenOff), Money(c.KeptDeposits), Money(c.Balance),
        StatusOf(c),
        Masked(c.Refusal),
        c.Invoice?.HoldedDocNumber, c.Invoice?.HoldedDocId,
        c.Invoice?.IssuedAt.InZone(orgTimeZone.Zone).Date.ToInvariantDate(),
        c.Invoice is { } i ? (i.BookingState ?? InvoiceBookingState.NotBooked).ToString() : null,
        Masked(c.Invoice?.BookingNote));

    private static string StatusOf(InvoiceService.CampInvoicing c) =>
        c.State == OrderState.InvoiceIssued ? Invoiced : c.Refusal is null ? Ready : NotReady;

    private static StoreCampRow Totals(IReadOnlyList<InvoiceService.CampInvoicing> shown)
    {
        string Sum(Func<InvoiceService.CampInvoicing, decimal> column) => Money(shown.Sum(column));
        return new StoreCampRow(
            "TOTAL", null, Sum(c => c.Total), Sum(c => c.Card), Sum(c => c.Bank), Sum(c => c.Other),
            Sum(c => c.Refunded), Sum(c => c.Returned), Sum(c => c.WrittenOff), Sum(c => c.KeptDeposits),
            Sum(c => c.Balance), null, null, null, null, null, null, null);
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string? Masked(string? text) => text is null ? null : IbanFormatter.MaskAllIn(text);
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record StoreCampList(int Year, IReadOnlyList<StoreCampRow> Camps);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record StoreCampRow(
    string Camp, Guid? Order, string Total, string Card, string Bank, string Other, string Refunded, string Returned,
    string WrittenOff, string KeptDeposits, string Balance, string? Status, string? Reason, string? Invoice,
    string? HoldedId, string? InvoiceDate, string? Booking, string? BookingNote);
