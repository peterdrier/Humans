using Humans.Store.Contracts;

namespace Humans.Store.Services.Dtos;

internal sealed record IndexData(
    int Year,
    IReadOnlyList<ProductDto> Catalog,
    IReadOnlyList<CounterpartyOrders> Counterparties)
{
    /// <summary>The active event's name; null before one exists.</summary>
    public string? EventName { get; init; }
}

internal sealed record CounterpartyOrders(
    OrderCounterpartyType CounterpartyType,
    Guid CounterpartyId,
    string DisplayName,
    IReadOnlyList<OrderDto> Orders);

internal sealed record OrderPageData(
    OrderDto Order,
    IReadOnlyList<ProductDto> Catalog,
    bool CanEdit,
    bool CanPay,
    bool IsStripeConfigured);
