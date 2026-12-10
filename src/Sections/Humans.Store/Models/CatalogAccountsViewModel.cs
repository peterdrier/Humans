using Humans.Store.Services.Dtos;
using JetBrains.Annotations;

namespace Humans.Store.Models;

internal sealed class CatalogAccountsViewModel
{
    /// <summary>The event's name, or the year before any event exists.</summary>
    public string EventLabel { get; init; } = string.Empty;

    public Guid? EventSettingsId { get; init; }
    public IReadOnlyList<CatalogAccountsRow> Rows { get; init; } = [];
    public ProductAccountChoices Choices { get; init; } = new([], [], []);
    public int MissingIncomeCount => Rows.Count(r => r.Income is null);
}

/// <summary><paramref name="Index"/> is the row's position in the posted list.</summary>
internal sealed record CatalogAccountsRow(
    int Index, ProductDto Product, int? Income, int? Cost, int? TeamUsage);

/// <summary>One posted row of the bulk accounts table.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
internal sealed class CatalogAccountsInput
{
    public Guid ProductId { get; set; }
    public int? Income { get; set; }
    public int? Cost { get; set; }
    public int? TeamUsage { get; set; }
}
