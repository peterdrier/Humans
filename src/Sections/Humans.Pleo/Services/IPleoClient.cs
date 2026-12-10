using NodaTime;
using NodaTime.Serialization.SystemTextJson;
using Humans.Pleo.Contracts;
using System.Text.Json;

namespace Humans.Pleo.Services;

/// <summary>Read-only: GETs and the <c>:search</c> POSTs. The key carries write scopes; nothing here uses them.</summary>
internal interface IPleoClient
{
    /// <summary>Requires a usable HTTP(S) base address, <c>PLEO_API_KEY</c> and <c>PLEO_COMPANY_ID</c>.</summary>
    bool IsConfigured { get; }

    /// <summary>Which of <c>PLEO_API_KEY</c> and <c>PLEO_COMPANY_ID</c> are unset, or null when both are set.</summary>
    string? MissingSettings { get; }

    /// <summary>Every accounting entry, raw, across all pages.</summary>
    Task<IReadOnlyList<JsonElement>> SearchEntriesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PleoAccountWire>> SearchAccountsAsync(CancellationToken ct = default);
    /// <summary>Every spending category, archived ones included: old entries still carry them.</summary>
    Task<IReadOnlyList<PleoCategoryWire>> SearchCategoriesAsync(CancellationToken ct = default);

    /// <summary>Active and deleted cardholders, so historical entries retain their names.</summary>
    Task<IReadOnlyList<PleoEmployeeWire>> ListEmployeesAsync(CancellationToken ct = default);
    Task<PleoBalanceWire> GetBalanceAsync(CancellationToken ct = default);

    /// <summary>The entry's receipts, each with a short-lived signed download URL.</summary>
    Task<IReadOnlyList<PleoReceiptWire>> ListReceiptsAsync(string entryId, CancellationToken ct = default);

    /// <summary>One receipt file, fetched live from Pleo's CDN and never stored.</summary>
    Task<PleoReceiptFile> GetReceiptFileAsync(string entryId, string receiptId, CancellationToken ct = default);
}

internal sealed record PleoMoneyWire(string? Currency, long? Minors);

internal sealed record PleoMerchantWire(string? Name, string? MerchantCategoryCode, PleoAddressWire? Address);

internal sealed record PleoAddressWire(string? Country);

internal sealed record PleoEntryWire(
    string? Id,
    string? EmployeeId,
    string? TeamId,
    string? AccountId,
    string? Family,
    string? SubFamily,
    string? Status,
    string? ExportStatus,
    string? ReviewStatus,
    [property: NodaTimeDefaultJsonConverter] OffsetDateTime? PerformedAt,
    [property: NodaTimeDefaultJsonConverter] OffsetDateTime? SettledAt,
    [property: NodaTimeDefaultJsonConverter] OffsetDateTime? BookkeepingDate,
    [property: NodaTimeDefaultJsonConverter] OffsetDateTime? CreatedAt,
    [property: NodaTimeDefaultJsonConverter] OffsetDateTime? UpdatedAt,
    PleoMoneyWire? TransactionValue,
    PleoMoneyWire? TotalBillValue,
    PleoMerchantWire? Merchant,
    string? Note,
    IReadOnlyList<string>? ReceiptIds);

internal sealed record PleoAccountWire(string Id, string? Code, string? Name, string? ExternalId, bool Archived);

/// <summary><paramref name="AccountId"/> is the chart account (<see cref="PleoAccountWire.Id"/>) the category books to.</summary>
internal sealed record PleoCategoryWire(string Id, string? Name, string? AccountId, bool Archived);

internal sealed record PleoEmployeeWire(string Id, string? FirstName, string? LastName, string? Code, bool IsDeleted);

internal sealed record PleoBalanceWire(string Currency, long Current, long Available, long PendingDebits);

internal sealed record PleoReceiptWire(string Id, string? MimeType, string? Url);

