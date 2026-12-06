namespace Humans.Store.Contracts;

internal sealed record SummaryDto(
    int Year,
    IReadOnlyList<OrderSummaryDto> ByCounterparty,
    IReadOnlyList<ProductAggregateDto> ByItem,
    CrossTabDto CrossTab)
{
    /// <summary>Null before any event exists.</summary>
    public Guid? EventSettingsId { get; init; }

    public string? EventName { get; init; }

    public IReadOnlyList<OrderSummaryDto> CampOrders { get; } = ByCounterparty
        .Where(r => r.CounterpartyType == OrderCounterpartyType.Camp).ToList();

    public decimal CampTotalDueEur => CampOrders.Sum(r => r.TotalDueEur);
    public decimal CampPaymentsTotalEur => CampOrders.Sum(r => r.PaymentsTotalEur);
    public decimal CampBalanceEur => CampOrders.Sum(r => r.BalanceEur);
}

internal sealed record ProductAggregateDto(
    Guid ProductId,
    string ProductName,
    long TotalQty,
    decimal TotalRevenueEur);

internal sealed record CrossTabDto(
    IReadOnlyList<CrossTabColumn> Products,
    IReadOnlyList<CrossTabRow> Counterparties);

internal sealed record CrossTabColumn(
    Guid ProductId,
    string ProductName,
    long TotalQty);

internal sealed record CrossTabRow(
    OrderCounterpartyType CounterpartyType,
    string CounterpartyName,
    IReadOnlyDictionary<Guid, long> QtyByProduct);
