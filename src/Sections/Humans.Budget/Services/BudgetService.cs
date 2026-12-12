using System.Globalization;
using System.Resources;
using Humans.Base.Extensions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Budget.Contracts;
using Humans.Budget.Data;
using Humans.Finance.Contracts;
using Humans.Teams.Contracts;
using Humans.Budget.Domain;
using Humans.Gdpr.Contracts;
using NodaTime;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;

namespace Humans.Budget.Services;

internal sealed class BudgetService(
    IBudgetRepository repository,
    IAuditLogService auditLogService,
    ITemporaryAuditImport auditImport,
    ISettingsService settingsService,
    ITeamService teamService,
    IUserService userService,
    ICurrentUserContext caller,
    ISystemRoleService systemRoles,
    IPermissionService permissions,
    IClock clock,
    ILogger<BudgetService> logger) : IBudgetManagement, IUserDataContributor
{
    /// <summary>GDPR export JSON key.</summary>
    internal const string BudgetChanges = "BudgetChanges";

    private const string TicketingSyncJobName = "Ticketing budget sync";

    public async Task<BudgetSaveResult<BudgetGroupDetail>> CreateGroupAsync(
        Guid budgetYearId, string name, bool isRestricted)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        if (TextRefusal(name, "Name", 256) is { } textRefusal)
            return new(Refusal: textRefusal);

        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var group = await repository.CreateGroupAsync(
            budgetYearId, name, isRestricted, changes, now);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation(
            "Created budget group '{Name}' in year {YearId}", name, budgetYearId);

        return new(ToGroupDetail(group));
    }

    public async Task<BudgetSaveResult<BudgetGroupDetail>> UpdateGroupAsync(
        Guid groupId, string name, int sortOrder, bool isRestricted)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        if (TextRefusal(name, "Name", 256) is { } textRefusal)
            return new(Refusal: textRefusal);

        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.UpdateGroupAsync(
            groupId, name, sortOrder, isRestricted, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget group {groupId} not found");
        return new();
    }

    public async Task<BudgetSaveResult<BudgetGroupDetail>> DeleteGroupAsync(Guid groupId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.DeleteGroupAsync(groupId, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget group {groupId} not found");

        logger.LogInformation("Deleted budget group {GroupId}", groupId);
        return new();
    }

    public async Task<BudgetSaveResult<BudgetCategoryDetail>> CreateCategoryAsync(
        Guid budgetGroupId, string name, decimal allocatedAmount,
        ExpenditureType expenditureType, Guid? teamId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        if (TextRefusal(name, "Name", 256) is { } textRefusal)
            return new(Refusal: textRefusal);

        if (ValidateMoneyAmount(allocatedAmount) is { } refusal)
            return new(Refusal: refusal);

        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var category = await repository.CreateCategoryAsync(
            budgetGroupId, name, allocatedAmount, expenditureType, teamId, changes, now);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation(
            "Created budget category '{Name}' in group {GroupId}", name, budgetGroupId);

        return new(ToCategoryDetail(category));
    }

    public async Task<BudgetSaveResult<BudgetCategoryDetail>> UpdateCategoryAsync(
        Guid categoryId, string name, decimal allocatedAmount,
        ExpenditureType expenditureType)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        if (TextRefusal(name, "Name", 256) is { } textRefusal)
            return new(Refusal: textRefusal);

        if (ValidateMoneyAmount(allocatedAmount) is { } refusal)
            return new(Refusal: refusal);

        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.UpdateCategoryAsync(
            categoryId, name, allocatedAmount, expenditureType, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget category {categoryId} not found");
        return new();
    }

    public async Task<BudgetSaveResult<BudgetCategoryDetail>> DeleteCategoryAsync(Guid categoryId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.DeleteCategoryAsync(categoryId, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget category {categoryId} not found");

        logger.LogInformation("Deleted budget category {CategoryId}", categoryId);
        return new();
    }

    public async Task<BudgetSaveResult> CreateLineItemAsync(
        Guid budgetCategoryId, string description, decimal amount,
        Guid? responsibleTeamId, string? notes, LocalDate? expectedDate,
        int vatRate)
    {
        if ((TextRefusal(description, "Description", 500)
             ?? TextRefusal(notes, "Notes", 2000, required: false)) is { } textRefusal)
            return new(Refusal: textRefusal);

        if (ValidateMoneyAmount(amount) is { } refusal)
            return new(Refusal: refusal);

        if (VatRateRefusal(vatRate) is { } vatRefusal)
            return new(Refusal: vatRefusal);

        var actorUserId = await RequireCategoryEditAsync(budgetCategoryId);
        var now = clock.GetCurrentInstant();

        var draft = new BudgetLineItemDraft(
            BudgetCategoryId: budgetCategoryId,
            Description: description,
            Amount: amount,
            ResponsibleTeamId: responsibleTeamId,
            Notes: notes,
            ExpectedDate: expectedDate,
            VatRate: vatRate);

        var changes = new List<BudgetAuditEntry>();
        await repository.CreateLineItemAsync(draft, changes, now);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation(
            "Created line item '{Description}' in category {CategoryId}",
            description, budgetCategoryId);

        return new();
    }

    public async Task<BudgetSaveResult> UpdateLineItemAsync(
        Guid lineItemId, string description, decimal amount,
        Guid? responsibleTeamId, string? notes, LocalDate? expectedDate,
        int vatRate)
    {
        if ((TextRefusal(description, "Description", 500)
             ?? TextRefusal(notes, "Notes", 2000, required: false)) is { } textRefusal)
            return new(Refusal: textRefusal);

        if (ValidateMoneyAmount(amount) is { } refusal)
            return new(Refusal: refusal);

        if (VatRateRefusal(vatRate) is { } vatRefusal)
            return new(Refusal: vatRefusal);

        var actorUserId = await RequireLineItemEditAsync(lineItemId);
        var now = clock.GetCurrentInstant();

        var update = new BudgetLineItemUpdate(
            LineItemId: lineItemId,
            Description: description,
            Amount: amount,
            ResponsibleTeamId: responsibleTeamId,
            Notes: notes,
            ExpectedDate: expectedDate,
            VatRate: vatRate);

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.UpdateLineItemAsync(update, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget line item {lineItemId} not found");
        return new();
    }

    private static string? TextRefusal(string? value, string label, int maxLength, bool required = true)
    {
        if (required && string.IsNullOrWhiteSpace(value))
            return $"{label} is required.";
        return value is not null && value.EnumerateRunes().Count() > maxLength
            ? $"{label} must be at most {maxLength} characters."
            : null;
    }

    private static string? ValidateMoneyAmount(decimal amount)
    {
        const decimal maxAmount = 9_999_999_999_999_999.99m;
        return amount < -maxAmount || amount > maxAmount || decimal.Round(amount, 2) != amount
            ? "Amounts must fit within 16 whole digits and two decimal places."
            : null;
    }

    private static string? ValidateFeePercentage(decimal percentage)
    {
        const decimal maxPercentage = 99_999_999_999_999.9999m;
        return percentage < -maxPercentage || percentage > maxPercentage || decimal.Round(percentage, 4) != percentage
            ? "Fee percentages must fit within 14 whole digits and four decimal places."
            : null;
    }

    private static string? VatRateRefusal(int vatRate) =>
        vatRate is < 0 or > 21 ? "VAT rate must be between 0 and 21." : null;

    public async Task<BudgetSaveResult> DeleteLineItemAsync(Guid lineItemId)
    {
        var actorUserId = await RequireLineItemEditAsync(lineItemId);
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var ok = await repository.DeleteLineItemAsync(lineItemId, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!ok)
            return new(Refusal: $"Budget line item {lineItemId} not found");

        logger.LogInformation("Deleted line item {LineItemId}", lineItemId);
        return new();
    }

    public async Task<TicketingProjectionSaveResult> UpdateTicketingProjectionAsync(
        Guid budgetGroupId, LocalDate? startDate, LocalDate? eventDate,
        int initialSalesCount, decimal dailySalesRate, decimal averageTicketPrice, int vatRate,
        decimal stripeFeePercent, decimal stripeFeeFixed, decimal platformFeePercent,
        bool refreshProjections = false, CancellationToken ct = default)
    {
        var actorUserId = await RequireFinanceAdminAsync(ct);
        if (VatRateRefusal(vatRate) is { } vatRefusal)
            return new(Refusal: vatRefusal);

        if ((ValidateMoneyAmount(dailySalesRate)
             ?? ValidateMoneyAmount(averageTicketPrice)
             ?? ValidateMoneyAmount(stripeFeeFixed)
             ?? ValidateFeePercentage(stripeFeePercent)
             ?? ValidateFeePercentage(platformFeePercent)) is { } decimalRefusal)
            return new(Refusal: decimalRefusal);

        var now = clock.GetCurrentInstant();

        var update = new TicketingProjectionUpdate(
            BudgetGroupId: budgetGroupId,
            StartDate: startDate,
            EventDate: eventDate,
            InitialSalesCount: initialSalesCount,
            DailySalesRate: dailySalesRate,
            AverageTicketPrice: averageTicketPrice,
            VatRate: vatRate,
            StripeFeePercent: stripeFeePercent,
            StripeFeeFixed: stripeFeeFixed,
            PlatformFeePercent: platformFeePercent);

        var changes = new List<BudgetAuditEntry>();
        var created = await repository.UpdateTicketingProjectionAsync(
            update, changes, now, ct, refreshProjections ? now.InUtc().Date : null);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation("Updated ticketing projection for group {GroupId}", budgetGroupId);
        return new(created);
    }

    /// <summary>After the save: a null actor is the nightly ticketing sync.</summary>
    private async Task AuditAsync(IEnumerable<BudgetAuditEntry> changes, Guid? actorUserId)
    {
        foreach (var change in changes)
        {
            if (actorUserId is { } actor)
                await auditLogService.LogAsync(BudgetAuditActions.BudgetChanged, change.EntityType, change.EntityId,
                    change.Description, actor, change.BudgetYearId, nameof(BudgetYear));
            else
                await auditLogService.LogAsync(BudgetAuditActions.BudgetChanged, change.EntityType, change.EntityId,
                    change.Description, TicketingSyncJobName, change.BudgetYearId, nameof(BudgetYear));
        }
    }

    /// <summary>
    /// Temporary: goes with <c>budget_audit_logs</c>. Leaves out rows older than the retention period, which the daily
    /// job would delete again, so they would never stop being pending.
    /// </summary>
    internal async Task<IReadOnlyList<TemporaryAuditImportRow>> GetPendingAuditCopiesAsync(CancellationToken ct = default)
    {
        var cutoff = clock.GetCurrentInstant() - Duration.FromDays(await settingsService.GetRetentionDaysAsync(ct));
        var rows = (await repository.GetLegacyAuditLogsAsync(ct)).Where(r => r.OccurredAt >= cutoff).ToList();
        var imported = await auditImport.GetImportedIdsAsync(rows.Select(r => r.Id).ToList(), ct);
        return rows
            .Where(r => !imported.Contains(r.Id))
            .Select(r => new TemporaryAuditImportRow(r.Id, BudgetAuditActions.BudgetChanged, r.EntityType, r.EntityId,
                r.Description, r.OccurredAt, r.ActorUserId, r.ActorUserId is null ? TicketingSyncJobName : null,
                r.BudgetYearId, nameof(BudgetYear)))
            .ToList();
    }

    /// <summary>Temporary: goes with <c>budget_audit_logs</c>. Audits one entry per budget year copied.</summary>
    internal async Task<int> CopyAuditLogToAuditAsync(Guid actorUserId, CancellationToken ct = default)
    {
        var pending = await GetPendingAuditCopiesAsync(ct);
        var written = await auditImport.ImportAsync(pending, ct);
        foreach (var year in pending.GroupBy(r => r.TargetId!.Value))
        {
            await auditLogService.LogAsync(BudgetAuditActions.BudgetAuditLogCopied, nameof(BudgetYear), year.Key,
                $"Copied {year.Count()} budget change entries into the audit log", actorUserId);
        }

        return written;
    }

    private static readonly ResourceManager Resources = new(typeof(BudgetResource));

    public BudgetSummaryResult ComputeBudgetSummary(IReadOnlyList<BudgetGroupDetail> groups)
    {
        var budgetLineItems = groups
            .SelectMany(g => g.Categories)
            .SelectMany(c => c.LineItems)
            .Where(li => !li.IsCashflowOnly)
            .ToList();

        var vatProjections = budgetLineItems
            .Where(li => li.VatRate > 0 && li.ExpectedDate.HasValue)
            .Select(li => new
            {
                VatAmount = VatCalculation.ComputePortion(li.Amount, li.VatRate),
                IsExpense = li.Amount > 0 // Income generates VAT liability (expense).
            })
            .ToList();

        var income = budgetLineItems.Where(li => li.Amount > 0).Sum(li => li.Amount);
        var expenses = budgetLineItems.Where(li => li.Amount < 0).Sum(li => li.Amount);
        var vatExpenses = vatProjections.Where(v => v.IsExpense).Sum(v => v.VatAmount);
        var vatCredits = vatProjections.Where(v => !v.IsExpense).Sum(v => v.VatAmount);

        var totalIncome = income + vatCredits;
        var totalExpenses = expenses - vatExpenses;
        var netBalance = totalIncome + totalExpenses;

        var incomeCategories = groups
            .SelectMany(g => g.Categories)
            .Select(c => (c.Name, Amount: c.LineItems.Where(li => li.Amount > 0 && !li.IsCashflowOnly).Sum(li => li.Amount),
                BudgetCategoryId: (Guid?)c.Id))
            .Where(c => c.Amount > 0)
            .ToList();

        if (vatCredits > 0)
            incomeCategories.Add((Resources.GetString("Budget_VatCredit", CultureInfo.CurrentUICulture)!, vatCredits, null));

        var incomeSlices = BuildSlices(incomeCategories);

        var expenseCategories = groups
            .SelectMany(g => g.Categories)
            .Select(c => (c.Name, Amount: Math.Abs(c.LineItems.Where(li => li.Amount < 0 && !li.IsCashflowOnly).Sum(li => li.Amount)),
                BudgetCategoryId: (Guid?)c.Id))
            .Where(c => c.Amount > 0)
            .ToList();

        if (vatExpenses > 0)
            expenseCategories.Add((Resources.GetString("Budget_VatLiability", CultureInfo.CurrentUICulture)!, vatExpenses, null));

        var profit = income + vatCredits - (Math.Abs(expenses) + vatExpenses);
        if (profit > 0)
        {
            expenseCategories.Add((Resources.GetString("Budget_CashReserves", CultureInfo.CurrentUICulture)!, profit * 0.9m, null));
            expenseCategories.Add((Resources.GetString("Budget_SpanishTaxes", CultureInfo.CurrentUICulture)!, profit * 0.1m, null));
        }

        var expenseSlices = BuildSlices(expenseCategories);

        return new BudgetSummaryResult
        {
            TotalIncome = totalIncome,
            TotalExpenses = totalExpenses,
            NetBalance = netBalance,
            IncomeSlices = incomeSlices,
            ExpenseSlices = expenseSlices
        };
    }

    public BudgetSummaryResult ComputeBudgetSummaryWithAvailable(IReadOnlyList<BudgetGroupDetail> groups)
    {
        var summary = ComputeBudgetSummary(groups);

        // Allocated minus line-item total (negative = expense, positive = income).
        var groupAvailable = groups
            .Where(g => !g.IsTicketingGroup)
            .Select(g => new
            {
                Name = string.Format(CultureInfo.CurrentCulture,
                    Resources.GetString("Budget_GroupAvailable", CultureInfo.CurrentUICulture)!, g.Name),
                Raw = g.AvailableAmount
            })
            .Where(b => b.Raw != 0)
            .ToList();

        var allExpenseEntries = summary.ExpenseSlices
            .Select(s => (s.Name, s.Amount, s.BudgetCategoryId))
            .Concat(groupAvailable.Where(b => b.Raw < 0).Select(b => (b.Name, Amount: Math.Abs(b.Raw), BudgetCategoryId: (Guid?)null)))
            .ToList();

        var allIncomeEntries = summary.IncomeSlices
            .Select(s => (s.Name, s.Amount, s.BudgetCategoryId))
            .Concat(groupAvailable.Where(b => b.Raw > 0).Select(b => (b.Name, Amount: b.Raw, BudgetCategoryId: (Guid?)null)))
            .ToList();

        return new BudgetSummaryResult
        {
            TotalIncome = summary.TotalIncome,
            TotalExpenses = summary.TotalExpenses,
            NetBalance = summary.NetBalance,
            IncomeSlices = BuildSlices(allIncomeEntries),
            ExpenseSlices = BuildSlices(allExpenseEntries)
        };
    }

    private static IReadOnlyList<BudgetSliceResult> BuildSlices(
        IReadOnlyCollection<(string Name, decimal Amount, Guid? BudgetCategoryId)> entries)
    {
        var total = entries.Sum(entry => entry.Amount);
        return entries.Select(entry => new BudgetSliceResult
        {
            BudgetCategoryId = entry.BudgetCategoryId,
            Name = entry.Name,
            Amount = entry.Amount,
            Percentage = total > 0 ? entry.Amount / total * 100 : 0
        }).ToList();
    }

    // The repository materializes projected weeks, so they never lag one sync behind.
    public async Task<int> SyncTicketingActualsAsync(
        Guid budgetYearId,
        IReadOnlyList<TicketingWeeklyActualsInput> weeklyActuals,
        CancellationToken ct = default)
    {
        // The nightly sync runs as the system and is audited under its job name.
        Guid? actorUserId = caller.SystemName is null ? await RequireFinanceAdminAsync(ct) : null;
        var now = clock.GetCurrentInstant();
        var today = now.InUtc().Date;

        var changes = new List<BudgetAuditEntry>();
        var changed = await repository.SyncTicketingActualsAsync(
            budgetYearId, weeklyActuals, today, changes, now, ct);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation(
            "Ticketing budget sync: {Created} line items created/updated for {Weeks} actual weeks + projections",
            changed, weeklyActuals.Count);

        return changed;
    }

    // From auto-generated revenue notes "N tickets" (projections use "~N").
    public int GetActualTicketsSold(BudgetGroupDetail ticketingGroup)
    {
        var revenueCategory = ticketingGroup.Categories
            .FirstOrDefault(c => string.Equals(c.Name, "Ticket Revenue", StringComparison.Ordinal));

        if (revenueCategory is null) return 0;

        var total = 0;
        foreach (var item in revenueCategory.LineItems)
        {
            if (!item.IsAutoGenerated) continue;
            if (item.Description.StartsWith("Projected: ", StringComparison.Ordinal)) continue;
            if (string.IsNullOrEmpty(item.Notes)) continue;

            var notes = item.Notes.TrimStart('~');
            var spaceIdx = notes.IndexOf(' ', StringComparison.Ordinal);
            if (spaceIdx > 0 && int.TryParse(
                notes.AsSpan(0, spaceIdx),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var count))
            {
                total += count;
            }
        }

        return total;
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        // Include audit rows left on accounts merged into this one. Asked with an archived id, the survivor's rows
        // count too.
        var allIds = (await userService.GetUserInfoAsync(userId, ct))?.AllUserIds ?? [userId];
        var entries = await repository.GetChangesForUsersAsync(allIds, ct);

        var shaped = entries.Select(bal => new
        {
            bal.EntityType,
            bal.FieldName,
            bal.Description,
            OccurredAt = bal.OccurredAt.ToIso8601()
        }).ToList();

        return [new UserDataSlice(BudgetChanges, shaped)];
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [BudgetChanges] =
                "Retained: append-only accounting audit ledger. Spanish law requires the books " +
                "and their supporting records be kept 6 years (Código de Comercio Art. 30) and " +
                "4 years for tax purposes (Ley 58/2003 Art. 66) — GDPR Art. 17(3)(b)."
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;

    public async Task<IReadOnlyList<BudgetYearSummarySnapshot>> GetAllYearsAsync(bool includeArchived = false, CancellationToken ct = default)
    {
        var years = await repository.GetAllYearsAsync(includeArchived, ct);
        return years.Select(year => new BudgetYearSummarySnapshot(
            year.Id,
            year.Year,
            year.Name,
            year.Status,
            year.IsArchived,
            year.Groups
                .Select(group => new BudgetGroupSummarySnapshot(
                    group.Id,
                    group.Name,
                    group.SortOrder,
                    group.IsRestricted,
                    group.IsDepartmentGroup))
                .ToList(),
            year.PlatformEventId)).ToList();
    }

    public async Task<BudgetYearDetail?> GetYearByIdAsync(Guid id, CancellationToken ct = default)
    {
        var year = await repository.GetYearByIdAsync(id, ct);
        return year is null ? null : ToYearDetail(year);
    }

    public async Task<BudgetYearDetail?> GetActiveYearAsync(CancellationToken ct = default)
    {
        var year = await repository.GetActiveYearAsync(ct);
        return year is null ? null : ToYearDetail(year);
    }

    internal static BudgetYearDetail ToYearDetail(BudgetYear year) =>
        new(
            year.Id,
            year.Year,
            year.Name,
            year.Status,
            year.IsArchived,
            year.Groups
                .Select(ToGroupDetail)
                .ToList(),
            year.PlatformEventId);

    internal static BudgetGroupDetail ToGroupDetail(BudgetGroup group) =>
        new(
            group.Id,
            group.BudgetYearId,
            group.Name,
            group.SortOrder,
            group.IsRestricted,
            group.IsDepartmentGroup,
            group.IsTicketingGroup,
            group.TicketingProjection is null
                ? null
                : new TicketingProjectionSnapshot(
                    group.TicketingProjection.StartDate,
                    group.TicketingProjection.EventDate,
                    group.TicketingProjection.InitialSalesCount,
                    group.TicketingProjection.DailySalesRate,
                    group.TicketingProjection.AverageTicketPrice,
                    group.TicketingProjection.VatRate,
                    group.TicketingProjection.StripeFeePercent,
                    group.TicketingProjection.StripeFeeFixed,
                    group.TicketingProjection.PlatformFeePercent),
            group.Categories
                .Select(ToCategoryDetail)
                .ToList());

    internal static BudgetCategoryDetail ToCategoryDetail(BudgetCategory category) =>
        new(
            category.Id,
            category.Name,
            category.AllocatedAmount,
            category.ExpenditureType,
            category.TeamId,
            category.SortOrder,
            category.LineItems
                .Select(item => new BudgetLineItemDetail(
                    item.Id,
                    item.Description,
                    item.Amount,
                    item.ResponsibleTeamId,
                    item.Notes,
                    item.ExpectedDate,
                    item.VatRate,
                    item.IsAutoGenerated,
                    item.IsCashflowOnly,
                    item.SortOrder))
                .ToList());

    public async Task<BudgetCategorySnapshot?> GetCategoryByIdAsync(Guid id, CancellationToken ct = default)
    {
        var category = await repository.GetCategoryByIdAsync(id, ct);
        if (category is null)
            return null;

        var teamIds = category.LineItems
            .Select(li => li.ResponsibleTeamId)
            .Where(tid => tid.HasValue)
            .Select(tid => tid!.Value)
            .Distinct()
            .ToList();

        var teamNamesById = new Dictionary<Guid, string>();
        if (teamIds.Count > 0)
        {
            var teams = await teamService.GetTeamsAsync(ct);
            foreach (var teamId in teamIds)
            {
                if (teams.TryGetValue(teamId, out var team))
                    teamNamesById[teamId] = team.Name;
            }
        }

        return new BudgetCategorySnapshot(
            category.Id,
            category.BudgetGroupId,
            category.Name,
            category.AllocatedAmount,
            category.ExpenditureType,
            category.TeamId,
            category.SortOrder,
            category.BudgetGroup is null
                ? null
                : new BudgetCategoryGroupSnapshot(
                    category.BudgetGroup.BudgetYearId,
                    category.BudgetGroup.Name,
                    category.BudgetGroup.IsRestricted,
                    category.BudgetGroup.IsTicketingGroup,
                    category.BudgetGroup.BudgetYear is null
                        ? null
                        : new BudgetCategoryYearSnapshot(
                            category.BudgetGroup.BudgetYear.Id,
                            category.BudgetGroup.BudgetYear.Name,
                            category.BudgetGroup.BudgetYear.IsArchived)),
            category.LineItems
                .Select(item => new BudgetCategoryLineItemSnapshot(
                    item.Id,
                    item.Description,
                    item.Amount,
                    item.ResponsibleTeamId,
                    item.ResponsibleTeamId is { } rtid && teamNamesById.TryGetValue(rtid, out var name) ? name : null,
                    item.Notes,
                    item.ExpectedDate,
                    item.VatRate,
                    item.IsAutoGenerated,
                    item.IsCashflowOnly,
                    item.SortOrder))
                .ToList());
    }

    public Task<Guid?> GetLineItemCategoryIdAsync(Guid id, CancellationToken ct = default) =>
        repository.GetLineItemCategoryIdAsync(id, ct);

    public async Task<int> GetProjectedRemainingTicketsAsync(
        Guid budgetGroupId, CancellationToken ct = default)
    {
        var projection = await repository.GetTicketingProjectionAsync(budgetGroupId, ct);
        return projection?.CalculateWeeks(clock.GetCurrentInstant().InUtc().Date)
            .Sum(week => week.Tickets) ?? 0;
    }

    public async Task<BudgetSaveResult<BudgetYearDetail>> CreateYearAsync(string year, string name)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        if ((TextRefusal(year, "Year identifier", 50)
             ?? TextRefusal(name, "Name", 256)) is { } textRefusal)
            return new(Refusal: textRefusal);

        var now = clock.GetCurrentInstant();

        var teamRefs = await GetBudgetableTeamsAsync();

        var draft = new BudgetYearDraft(
            Id: Guid.NewGuid(),
            Year: year,
            Name: name,
            BudgetableTeams: teamRefs,
            Now: now);

        var changes = new List<BudgetAuditEntry>();
        await repository.CreateYearWithScaffoldAsync(draft, changes);
        await AuditAsync(changes, actorUserId);

        logger.LogInformation(
            "Created budget year {Year} ({Name}) with {TeamCount} department categories",
            year, name, teamRefs.Count);

        return new(new BudgetYearDetail(
            draft.Id,
            year,
            name,
            BudgetYearStatus.Draft,
            IsArchived: false,
            Groups: []));
    }

    public async Task<BudgetYearMutationResult> UpdateYearStatusAsync(Guid yearId, BudgetYearStatus status)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var result = await repository.UpdateYearStatusAsync(yearId, status, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!result.Succeeded) return result;

        logger.LogInformation(
            "Updated budget year {YearId} status to {NewStatus}",
            yearId, status);
        return result;
    }

    public async Task<BudgetYearMutationResult> UpdateYearAsync(Guid yearId, string year, string name, string? platformEventId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        platformEventId = string.IsNullOrWhiteSpace(platformEventId) ? null : platformEventId.Trim();

        if ((TextRefusal(year, "Year identifier", 50)
             ?? TextRefusal(name, "Name", 256)
             ?? TextRefusal(platformEventId, "Ticketing platform event ID", 256, required: false)) is { } textRefusal)
            return new(Refusal: textRefusal);

        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var result = await repository.UpdateYearAsync(
            yearId, year, name, platformEventId, changes, now);
        await AuditAsync(changes, actorUserId);
        return result;
    }

    public async Task<BudgetYearMutationResult> ArchiveYearAsync(Guid yearId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var result = await repository.ArchiveYearAsync(yearId, changes, now);
        await AuditAsync(changes, actorUserId);
        if (!result.Succeeded) return result;

        logger.LogInformation("Archived budget year {YearId}", yearId);
        return result;
    }

    private async Task<List<BudgetableTeamRef>> GetBudgetableTeamsAsync() =>
        (await teamService.GetTeamsAsync()).Values
            .Where(t => t.IsActive && t.HasBudget)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => new BudgetableTeamRef(t.Id, t.Name))
            .ToList();

    public async Task<int> SyncDepartmentsAsync(Guid budgetYearId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var teamRefs = await GetBudgetableTeamsAsync();

        var changes = new List<BudgetAuditEntry>();
        var created = await repository.SyncDepartmentCategoriesAsync(
            budgetYearId, teamRefs, changes, now);
        await AuditAsync(changes, actorUserId);

        if (created > 0)
            logger.LogInformation(
                "Synced {Count} departments into budget year {YearId}",
                created, budgetYearId);

        return created;
    }

    public async Task<EnsureTicketingGroupResult> EnsureTicketingGroupAsync(Guid budgetYearId)
    {
        var actorUserId = await RequireFinanceAdminAsync();
        var now = clock.GetCurrentInstant();

        var changes = new List<BudgetAuditEntry>();
        var created = await repository.EnsureTicketingGroupAsync(budgetYearId, changes, now);
        await AuditAsync(changes, actorUserId);

        if (created)
            logger.LogInformation("Added ticketing group to budget year {YearId}", budgetYearId);

        return new EnsureTicketingGroupResult(
            created,
            created
                ? "Ticketing group added to this budget year."
                : "Ticketing group already exists for this budget year.");
    }

    public Task<bool> CanViewCategoryAsync(BudgetCategorySnapshot category, CancellationToken ct = default) =>
        CanAsync(category, editing: false, ct);

    public Task<bool> CanEditCategoryAsync(BudgetCategorySnapshot category, CancellationToken ct = default) =>
        CanAsync(category, editing: true, ct);

    /// <summary>
    /// Finance Admin sees and edits everything. Otherwise restricted and ticketing groups are closed; holding
    /// Budget.Edit anywhere opens the category pages, and editing needs it on the category's team in an open year.
    /// </summary>
    private async Task<bool> CanAsync(BudgetCategorySnapshot category, bool editing, CancellationToken ct)
    {
        if (caller.UserId is not { } userId)
            return false;
        if (await IsFinanceAdminAsync(userId, ct))
            return true;
        if (category.BudgetGroup?.IsRestricted == true || category.BudgetGroup?.IsTicketingGroup == true)
            return false;
        if (!editing)
            return (await permissions.GetOwnersAsync(BudgetPermissions.Edit, ct)).Count > 0;
        if (category.BudgetGroup?.BudgetYear?.IsArchived == true || category.TeamId is not { } teamId)
            return false;
        return await permissions.HasAsync(BudgetPermissions.Edit, new Owner(TeamOwner.Kind, teamId), ct);
    }

    private async Task<Guid> RequireFinanceAdminAsync(CancellationToken ct = default)
    {
        var userId = caller.RequireUserId();
        if (!await IsFinanceAdminAsync(userId, ct))
            throw new AccessDeniedException("Only Finance Admin or Admin does this.");
        return userId;
    }

    /// <summary>A missing category leaves the not-found answer to Finance Admin.</summary>
    private async Task<Guid> RequireCategoryEditAsync(Guid categoryId, CancellationToken ct = default)
    {
        var userId = caller.RequireUserId();
        var allowed = await GetCategoryByIdAsync(categoryId, ct) is { } category
            ? await CanAsync(category, editing: true, ct)
            : await IsFinanceAdminAsync(userId, ct);
        if (!allowed)
            throw new AccessDeniedException("Only Finance Admin or the category's department edits its line items.");
        return userId;
    }

    private async Task<Guid> RequireLineItemEditAsync(Guid lineItemId, CancellationToken ct = default) =>
        await repository.GetLineItemCategoryIdAsync(lineItemId, ct) is { } categoryId
            ? await RequireCategoryEditAsync(categoryId, ct)
            : await RequireFinanceAdminAsync(ct);

    /// <summary>A cookie can still carry a merged-away id; the roles live on the surviving account.</summary>
    private async Task<bool> IsFinanceAdminAsync(Guid userId, CancellationToken ct)
    {
        if ((await userService.GetUserInfoAsync(userId, ct))?.Id is not { } survivorId)
            return false;
        return await systemRoles.IsUserAdminAsync(survivorId, ct)
            || await systemRoles.HasActiveRoleAsync(survivorId, FinanceRoles.FinanceAdmin, ct);
    }
}
