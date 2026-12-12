using Humans.Budget.Data;
using Humans.Budget.Contracts;
using NodaTime;

namespace Humans.Budget.Services;

/// <summary>An interface rather than the concrete <c>BudgetService</c> because the ticketing bridge's tests substitute it.</summary>
internal interface IBudgetManagement : IBudgetService
{
    Task<IReadOnlyList<BudgetYearSummarySnapshot>> GetAllYearsAsync(bool includeArchived = false, CancellationToken ct = default);
    Task<BudgetSaveResult<BudgetYearDetail>> CreateYearAsync(string year, string name);
    Task<BudgetYearMutationResult> UpdateYearStatusAsync(Guid yearId, BudgetYearStatus status);
    Task<BudgetYearMutationResult> UpdateYearAsync(Guid yearId, string year, string name, string? platformEventId);
    Task<BudgetYearMutationResult> ArchiveYearAsync(Guid yearId);

    Task<int> SyncDepartmentsAsync(Guid budgetYearId);
    Task<EnsureTicketingGroupResult> EnsureTicketingGroupAsync(Guid budgetYearId);

    Task<TicketingProjectionSaveResult> UpdateTicketingProjectionAsync(Guid budgetGroupId, LocalDate? startDate, LocalDate? eventDate,
        int initialSalesCount, decimal dailySalesRate, decimal averageTicketPrice, int vatRate,
        decimal stripeFeePercent, decimal stripeFeeFixed, decimal platformFeePercent,
        bool refreshProjections = false, CancellationToken ct = default);

    /// <summary>
    /// Upserts the completed weeks' revenue and fee rows, refreshes the learned projection parameters from them, and
    /// re-materializes projected weeks. Returns line items created or updated. Finance Admin, or the nightly job,
    /// audited as automation.
    /// </summary>
    Task<int> SyncTicketingActualsAsync(
        Guid budgetYearId,
        IReadOnlyList<TicketingWeeklyActualsInput> weeklyActuals,
        CancellationToken ct = default);

    /// <summary>Remaining ticket count from the same weekly policy as materialized projections.</summary>
    Task<int> GetProjectedRemainingTicketsAsync(
        Guid budgetGroupId, CancellationToken ct = default);

    /// <summary>Through completed weeks, from the revenue line items' notes.</summary>
    int GetActualTicketsSold(BudgetGroupDetail ticketingGroup);

    Task<BudgetSaveResult<BudgetGroupDetail>> CreateGroupAsync(Guid budgetYearId, string name, bool isRestricted);
    Task<BudgetSaveResult<BudgetGroupDetail>> UpdateGroupAsync(Guid groupId, string name, int sortOrder, bool isRestricted);
    Task<BudgetSaveResult<BudgetGroupDetail>> DeleteGroupAsync(Guid groupId);

    Task<BudgetSaveResult<BudgetCategoryDetail>> CreateCategoryAsync(Guid budgetGroupId, string name, decimal allocatedAmount, ExpenditureType expenditureType, Guid? teamId);
    Task<BudgetSaveResult<BudgetCategoryDetail>> UpdateCategoryAsync(Guid categoryId, string name, decimal allocatedAmount, ExpenditureType expenditureType);
    Task<BudgetSaveResult<BudgetCategoryDetail>> DeleteCategoryAsync(Guid categoryId);

    /// <summary>The caller may open the category's page.</summary>
    Task<bool> CanViewCategoryAsync(BudgetCategorySnapshot category, CancellationToken ct = default);

    /// <summary>The caller may edit the category's line items.</summary>
    Task<bool> CanEditCategoryAsync(BudgetCategorySnapshot category, CancellationToken ct = default);

    Task<Guid?> GetLineItemCategoryIdAsync(Guid id, CancellationToken ct = default);
    Task<BudgetSaveResult> CreateLineItemAsync(Guid budgetCategoryId, string description, decimal amount, Guid? responsibleTeamId, string? notes, LocalDate? expectedDate, int vatRate);
    Task<BudgetSaveResult> UpdateLineItemAsync(Guid lineItemId, string description, decimal amount, Guid? responsibleTeamId, string? notes, LocalDate? expectedDate, int vatRate);
    Task<BudgetSaveResult> DeleteLineItemAsync(Guid lineItemId);

    BudgetSummaryResult ComputeBudgetSummaryWithAvailable(IReadOnlyList<BudgetGroupDetail> groups);
}
