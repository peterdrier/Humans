using Microsoft.AspNetCore.Mvc.ModelBinding;
using Humans.Teams.Contracts;
using Humans.Budget.Contracts;
using Humans.Finance.Contracts;
using Humans.Budget.Services;
using NodaTime;

namespace Humans.Budget.Models;

internal sealed class FinanceOverviewViewModel
{
    public required BudgetYearDetail Year { get; init; }
    public required IReadOnlyList<BudgetYearSummarySnapshot> AllYears { get; init; }

    // Unlike the member summary, includes restricted groups.
    public decimal TotalIncome { get; init; }
    public decimal TotalExpenses { get; init; }
    public decimal NetBalance { get; init; }
    public required IReadOnlyList<BudgetSliceResult> IncomeSlices { get; init; }
    public required IReadOnlyList<BudgetSliceResult> ExpenseSlices { get; init; }

    /// <summary>Keyed by BudgetCategoryId.</summary>
    public IReadOnlyDictionary<Guid, CategoryActualRow> HoldedActualsByCategory { get; init; } =
        new Dictionary<Guid, CategoryActualRow>();
}

internal sealed class TicketingProjectionUpdateForm
{
    public LocalDate? StartDate { get; init; }
    public LocalDate? EventDate { get; init; }
    [BindRequired]
    public int InitialSalesCount { get; init; }
    [BindRequired]
    public decimal DailySalesRate { get; init; }
    [BindRequired]
    public decimal AverageTicketPrice { get; init; }
    [BindRequired]
    public int VatRate { get; init; }
    [BindRequired]
    public decimal StripeFeePercent { get; init; }
    [BindRequired]
    public decimal StripeFeeFixed { get; init; }
    [BindRequired]
    public decimal PlatformFeePercent { get; init; }
    public Guid BudgetYearId { get; init; }
}

internal sealed class DepartmentBudgetViewModel
{
    public required BudgetYearDetail Year { get; init; }
    public required HashSet<Guid> EditableTeamIds { get; init; }
    public bool IsFinanceAdmin { get; init; }
}

internal sealed class CategoryDetailViewModel
{
    public required BudgetCategorySnapshot Category { get; init; }
    public bool CanEdit { get; init; }
    public required IReadOnlyList<TeamInfo> Teams { get; init; }
}

internal sealed class BudgetSummaryViewModel
{
    public required string YearName { get; init; }
    public decimal TotalIncome { get; init; }
    public decimal TotalExpenses { get; init; }
    public decimal NetBalance { get; init; }
    public required IReadOnlyList<BudgetSliceResult> IncomeSlices { get; init; }
    public required IReadOnlyList<BudgetSliceResult> ExpenseSlices { get; init; }
    public bool CanEditBudget { get; init; }
}

/// <summary>A virtual VAT cash flow entry for a line item with VatRate &gt; 0.</summary>
internal sealed class VatProjection
{
    public required string SourceDescription { get; init; }
    public decimal VatAmount { get; init; }
    public LocalDate SettlementDate { get; init; }
    public int VatRate { get; init; }
    public bool IsExpense { get; init; }

    /// <summary>Shaping only: the tax math is Finance's <see cref="VatCalculation"/>. Ordered by settlement date.</summary>
    public static List<VatProjection> ForLineItems(IEnumerable<BudgetCategoryLineItemSnapshot> lineItems) =>
        [.. lineItems
            .Where(li => li.VatRate > 0 && li.ExpectedDate.HasValue)
            .Select(li => new VatProjection
            {
                SourceDescription = li.Description,
                VatAmount = VatCalculation.ComputePortion(li.Amount, li.VatRate),
                SettlementDate = VatCalculation.ComputeSettlementDate(li.ExpectedDate!.Value),
                VatRate = li.VatRate,
                IsExpense = li.Amount > 0,
            })
            .OrderBy(v => v.SettlementDate)];
}

/// <summary>Whether the viewer may change a category, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum CategoryAccess
{
    Editable,
    ReadOnly,
}
