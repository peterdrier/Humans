using Humans.Settings.Contracts;
using Humans.Store.Services.Dtos;

namespace Humans.Store.Models;

internal sealed class CatalogAdminViewModel
{
    /// <summary>The event's name, or the year before any event exists.</summary>
    public string EventLabel { get; init; } = string.Empty;
    public Guid? EventSettingsId { get; init; }
    public IReadOnlyList<EventSettingsInfo> Events { get; init; } = [];
    public IReadOnlyList<ProductDto> Products { get; init; } = [];
}

/// <summary>Whether a product can be ordered, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum ProductState
{
    Active,
    Inactive,
}
