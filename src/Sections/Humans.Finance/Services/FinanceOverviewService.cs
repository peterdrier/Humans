using System.Globalization;
using Humans.Base.Interfaces;
using Humans.Budget.Contracts;
using Humans.Expenses.Contracts;
using Humans.Audit.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Models;
using Humans.Holded.Contracts;
using Humans.Pleo.Contracts;
using Humans.Stripe.Contracts;
using Microsoft.Extensions.Options;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>/Finance's figures, composed from the pages that own each one: balances from the Holded ledger mirror,
/// creditors, SEPA transfers and recon from this section, the review queue from Expenses, plan and actuals from Budget and Cash flow,
/// the Pleo wallet from Pleo. Its one table is the Stripe ledger links the Finance tab on /Settings edits. Also the two
/// read-only close-out drill-downs it links to: supplier recon and Stripe recon.</summary>
internal sealed class FinanceOverviewService(
    IOrgTimeZone orgTimeZone,
    IHoldedService holded,
    IFinanceService finance,
    IFinanceAdminService financeAdmin,
    IExpenseReportService expenseReports,
    IBudgetService budget,
    CashFlowService cashFlow,
    IPleoService pleo,
    IStripeMirrorService stripe,
    IOptions<SepaOptions> sepa,
    IFinanceRepository repo,
    IAuditLogService audit,
    FinanceCaller financeCaller,
    IClock clock) : IApplicationService
{
    private DateTimeZone OrgZone => orgTimeZone.Zone;

    public async Task<FinancialStatementsVm> GetStatementsAsync(
        LocalDate? from, LocalDate? to, StatementMode mode, StatementReport report,
        int? year = null, bool custom = false, CancellationToken ct = default)
    {
        if (mode == StatementMode.Spain && report == StatementReport.NetAssets)
            report = StatementReport.Income;
        if (year is { } selected)
        {
            from = new LocalDate(selected, 1, 1);
            to = new LocalDate(selected, 12, 31);
        }
        var fallback = custom || from.HasValue || to.HasValue ? "custom" : "ytd";
        var now = clock.GetCurrentInstant();
        var today = now.InZone(OrgZone).Date;
        var sync = await holded.GetLedgerSyncedAtAsync(ct);
        var through = sync?.InZone(OrgZone).Date ?? today;
        var noCurrentSweep = from is null && to is null && through.Year < today.Year;
        var end = to ?? (noCurrentSweep ? today : through);
        var start = from ?? new LocalDate(end.Year, 1, 1);
        var issues = new List<StatementIssue>();
        IReadOnlyList<int> pastYears = [];
        FinancialStatementsVm Unavailable(string reason) =>
            new(start, end, today, sync, mode, report, null, null, reason, null, issues, pastYears, fallback);

        if (sync is null) return Unavailable("No ledger sweep has finished. Ask a Finance admin to sync Holded.");
        if (now - sync.Value > Duration.FromHours(36))
            issues.Add(new("The nightly ledger sweep is overdue. These are last known amounts. Check the Holded sync before using them."));

        // The totals enumerate every posted account, including archived, zero-net and chartless accounts.
        var balances = await holded.GetAccountBalancesAsync(ct);
        if (balances.Count == 0) return Unavailable("The ledger mirror contains no entries. Ask a Finance admin to check the full sync.");
        var chart = (await holded.GetChartAsync(ct)).ToDictionary(a => a.Number);
        var lines = new List<HoldedLedgerLineInfo>();
        foreach (var (number, balance) in balances)
        {
            var account = await holded.GetLedgerLinesAsync(number, ct);
            if (account.Count == 0 || account.Sum(l => l.Debit - l.Credit) != balance)
                return Unavailable($"The lines for account {number} disagree with the ledger totals. Retry after the sweep finishes.");
            lines.AddRange(account);
            if (!chart.ContainsKey(number))
                issues.Add(new("Missing from the chart. The journal amounts use the account number alone.", number));
        }
        foreach (var account in chart.Values)
        {
            var difference = balances.GetValueOrDefault(account.Number) - account.HoldedBalance;
            if (difference != 0m)
                issues.Add(new("Whole ledger less Holded chart. Check for missing or unconfirmed postings.", account.Number, Difference: difference));
        }
        if (sync != await holded.GetLedgerSyncedAtAsync(ct))
            return Unavailable("Holded finished a sweep during this read. Reload the statement.");

        var firstByYear = lines.Select(l => l.Date.InZone(OrgZone).Date)
            .GroupBy(day => day.Year).ToDictionary(g => g.Key, g => g.Min());
        // A posting proves the year exists. Offer its full range only once a sweep has covered December.
        pastYears = [.. firstByYear.Keys.Where(y => y < today.Year && new LocalDate(y, 12, 31) <= through).OrderDescending()];
        if (start > end) return Unavailable("Choose a start date on or before the end date.");
        if (end > today) return Unavailable("Choose an end date no later than today. For planned spending, open the cash forecast.");
        if (noCurrentSweep) return Unavailable($"No ledger sweep has finished in {today.Year}. Choose an earlier period or check Holded sync.");
        if (end > through) return Unavailable("The last ledger sweep predates the end date. Choose an earlier date or ask a Finance admin to sync Holded.");
        var firstDay = firstByYear.Values.Min();
        var firstYear = firstDay.Year;
        if (end < firstDay) return Unavailable("There are no mirrored postings through this date. Choose a later end date.");
        if (start.Year < firstYear)
            return Unavailable($"The first mirrored postings are in {firstYear}. Choose a period starting in that year or later.");
        // A quiet start needs both a prior book and later evidence of this year's coverage.
        int MissingYear(LocalDate begin, LocalDate finish) =>
            Enumerable.Range(begin.Year, finish.Year - begin.Year + 1)
                .FirstOrDefault(y => !firstByYear.TryGetValue(y, out var first)
                    || first > finish && !firstByYear.ContainsKey(y - 1));
        var gap = MissingYear(start, end);
        if (gap != 0) return Unavailable($"No mirrored postings in {gap} through the end date. Check ledger coverage in Holded.");
        var current = StatementLedger.Build(lines, chart, OrgZone, start, end, mode, report);
        var previousStart = start.PlusYears(-1);
        var previousEnd = end.PlusYears(-1);
        var missing = MissingYear(previousStart, previousEnd);
        var prior = missing == 0
            ? StatementLedger.Build(lines, chart, OrgZone, previousStart, previousEnd, mode, report)
            : null;
        return new(start, end, today, sync, mode, report, current, prior, null,
            prior is not null ? null : missing < firstYear
                ? $"No prior-year comparison. Mirrored entries start in {firstYear}."
                : $"No prior-year comparison. No entries in {missing} through the comparison date.", issues, pastYears,
            year is { } y && pastYears.Contains(y) ? y.ToString(CultureInfo.InvariantCulture) : fallback);
    }

    public async Task<FinanceOverviewVm> GetAsync(CancellationToken ct = default)
    {
        var today = clock.GetCurrentInstant().InZone(OrgZone).Date;

        var syncedAt = await holded.GetLedgerSyncedAtAsync(ct);
        var ledger = syncedAt is null ? null : await GetCashAccountsAsync(ct);

        var (creditors, _, creditorsUnavailable) = await finance.ListCreditorAccountsAsync(ct);
        var recon = await finance.GetExpenseReconAsync(null, ct);
        var queue = await expenseReports.GetReviewQueueAsync(ct);
        // Paired over the bank-feed mirror as it stands: no Holded call.
        var (transfers, sepaUnavailable, _, bankFeedError, _) = await financeAdmin.GetSepaPayoutsAsync(ct: ct);

        var year = await budget.GetActiveYearAsync(ct);
        FinanceBudgetVm? budgetVm = null;
        FinanceRunwayVm? runway = null;
        FinanceIncomeVm? income = null;
        if (year is not null)
        {
            if (int.TryParse(year.Year, NumberStyles.None, CultureInfo.InvariantCulture, out var calendarYear))
                budgetVm = BuildBudget(year, await finance.GetActualsForYearAsync(calendarYear, ct));

            var ticketSales = await cashFlow.GetGrossTicketRevenueAsync(year, ct);
            runway = BuildRunway(CashFlowService.Build(year, "monthly", ticketSales), today);
            income = BuildIncome(year, budget.ComputeBudgetSummary(year.Groups), ticketSales);
        }

        var work = BuildWork(queue, creditors, recon, transfers, sepaUnavailable ?? bankFeedError);
        return new FinanceOverviewVm(
            syncedAt,
            ledger,
            BuildOwed(creditors, ledger?.TaxesOwed) with { Unavailable = creditorsUnavailable },
            work with { CreditorsUnavailable = creditorsUnavailable },
            budgetVm,
            runway,
            income,
            BuildSepaInProgress(transfers));
    }

    /// <summary>The ledger cards behind /Finance's Cash on hand. Null when the ledger mirror never synced.</summary>
    public async Task<FinanceLedgerCardsVm?> GetCashAccountsAsync(CancellationToken ct = default)
    {
        if (await holded.GetLedgerSyncedAtAsync(ct) is null) return null;
        var today = clock.GetCurrentInstant().InZone(OrgZone).Date;
        var balances = await holded.GetAccountBalancesAsync(ct);
        var chart = await holded.GetChartAsync(ct);
        var filings = await TaxFilingsAsync(chart, today, ct);
        var sources = StripeSources(chart.Where(a => IsStripeGateway(a.Number)).Select(a => a.Number),
            await repo.GetStripeLedgerLinksAsync(ct), await stripe.GetEurBalancesAsync(ct));
        sources[PleoBooking.PleoTreasury] = PleoSource(await pleo.GetWalletBalanceAsync(ct));
        return BuildLedgerCards(chart, balances, filings, sources,
            sepa.Value.TreasuryLedgerAccount, await BankFeedAsync(today, ct));
    }

    /// <summary>Null when no treasury account is configured: there is then no feed to mirror.</summary>
    private async Task<FinanceBankFeedVm?> BankFeedAsync(LocalDate today, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sepa.Value.TreasuryAccountId)) return null;
        var mirror = await holded.GetBankMovementsAsync(
            sepa.Value.TreasuryAccountId, today.PlusDays(-Service.FeedWindowDays), today, ct);
        return mirror.LastSyncAt is null
            ? new FinanceBankFeedVm(null, null)
            : new FinanceBankFeedVm(mirror.Movements.Count(m => !Service.IsReconciled(m)), mirror.LastSyncAt);
    }

    /// <summary>/Finance/SupplierRecon: possible double supplier documents, quotes booked as purchases and unreconciled
    /// treasury lines for <paramref name="year"/> (this year when null). Mirrors only, nothing written.</summary>
    public async Task<SupplierReconVm> GetSupplierReconAsync(int? year, CancellationToken ct = default)
    {
        var today = clock.GetCurrentInstant().InZone(OrgZone).Date;
        var y = year ?? today.Year;
        var (from, to) = YearWindow(y, today, 0);

        var mirror = await holded.GetPurchaseDocumentsAsync(ct);
        var contacts = await holded.GetContactsAsync(ct);
        var memberContacts = SupplierRecon.MemberContactIds(await repo.GetCreditorContactsAsync(ct), contacts.Contacts);
        var docs = SupplierRecon.SupplierDocs(mirror.Docs, memberContacts);

        var (feed, feedSyncedAt, feedUnavailable) = await TreasuryFeedAsync(from, to, ct);
        var bankLines = new List<SupplierBankLine>();
        if (feed is not null)
        {
            // Paired over the bank-feed mirror as it stands: no Holded call.
            var (transfers, _, _, _, _) = await financeAdmin.GetSepaPayoutsAsync(ct: ct);
            var sepaIds = transfers
                .SelectMany(t => new[] { t.HoldedBankMovementId, t.CandidateBankMovementId, t.BatchLine?.MovementId })
                .OfType<string>().Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            var topUps = (await pleo.GetSettledEntriesAsync(
                    from.PlusDays(-PleoBooking.MatchDays), to.PlusDays(PleoBooking.MatchDays), ct))
                .Where(PleoBooking.IsTopUp)
                .Select(e => (e.SettledAt.InZone(OrgZone).Date, e.AmountEur!.Value))
                .ToList();
            bankLines = SupplierRecon.BankLines(feed, sepaIds, topUps, docs);
        }

        return new SupplierReconVm(
            y, mirror.LastSyncAt, feedSyncedAt, feedUnavailable,
            feed is { Count: > 0 } ? feed.Min(m => m.Date) : null,
            SupplierRecon.Duplicates(docs, y),
            [.. docs.Where(d => d.IsProforma && d.Date.Year == y)],
            bankLines,
            docs);
    }

    /// <summary>/Finance/StripeRecon: every 441 account Cash on hand shows, or one linked, beside its Stripe account
    /// for <paramref name="year"/> (this year when null). Mirrors only, nothing written.</summary>
    public async Task<StripeReconVm> GetStripeReconAsync(int? year, CancellationToken ct = default)
    {
        var today = clock.GetCurrentInstant().InZone(OrgZone).Date;
        var y = year ?? today.Year;
        var (from, to) = YearWindow(y, today, StripeLedgerRecon.PayoutMatchDays);

        var links = await repo.GetStripeLedgerLinksAsync(ct);
        var balances = await holded.GetAccountBalancesAsync(ct);
        var accounts = (await holded.GetChartAsync(ct))
            .Where(a => links.ContainsKey(a.Number)
                        || (IsStripeGateway(a.Number) && (!a.Archived || balances.GetValueOrDefault(a.Number) != 0m)))
            .ToList();
        var ledger = new Dictionary<int, IReadOnlyList<HoldedLedgerLineInfo>>();
        foreach (var account in accounts)
            ledger[account.Number] = await holded.GetLedgerLinesAsync(account.Number, ct);
        var (feed, feedSyncedAt, feedUnavailable) = await TreasuryFeedAsync(from, to, ct);

        return new StripeReconVm(
            y, await holded.GetLedgerSyncedAtAsync(ct), feedSyncedAt, feedUnavailable,
            StripeLedgerRecon.Build(y, accounts, links, balances, ledger,
                await stripe.GetEurBalancesAsync(ct), await stripe.GetAccountActivityAsync(ct), feed, OrgZone));
    }

    /// <summary>The year, widened by <paramref name="slackDays"/> each side and never past today.</summary>
    private static (LocalDate From, LocalDate To) YearWindow(int year, LocalDate today, int slackDays)
    {
        var to = new LocalDate(year, 12, 31).PlusDays(slackDays);
        return (new LocalDate(year, 1, 1).PlusDays(-slackDays), to < today ? to : today);
    }

    /// <summary>The treasury feed as last mirrored; null with the reason when there is none to read.</summary>
    private async Task<(IReadOnlyList<HoldedBankMovementDto>? Feed, Instant? SyncedAt, string? Unavailable)>
        TreasuryFeedAsync(LocalDate from, LocalDate to, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sepa.Value.TreasuryAccountId))
            return (null, null, "No treasury account is configured (Sepa:TreasuryAccountId).");
        var mirror = await holded.GetBankMovementsAsync(sepa.Value.TreasuryAccountId, from, to, ct);
        return mirror.LastSyncAt is null
            ? (null, null, "Holded's bank feed has not been mirrored yet.")
            : (mirror.Movements, mirror.LastSyncAt, null);
    }

    private static bool Under(int accountNum, string prefix) =>
        accountNum.ToString(CultureInfo.InvariantCulture).StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>A 441 subaccount. 44100000 itself is the chart's generic debtors account, not a Stripe gateway.</summary>
    internal static bool IsStripeGateway(int accountNum) => Under(accountNum, "441") && accountNum % 100000 != 0;

    private static readonly (string Prefix, string Name)[] ReceivableGroups =
    [
        ("430", "Customers (430)"),
        ("440", "Other debtors (440)"),
        ("470", "Hacienda and public bodies (470)"),
    ];

    private static FinanceAccountSourceVm PleoSource(PleoWalletBalance? wallet) => wallet is null
        ? new FinanceAccountSourceVm(null, "/Finance/Pleo", "Pleo has not been swept yet.")
        : new FinanceAccountSourceVm(wallet.CurrentEur, "/Finance/Pleo", ReadAt: wallet.SyncedAt);

    /// <summary>Every Stripe ledger account gets a source, unknown when no Stripe account is linked to it or the
    /// mirror holds no EUR balance for the linked one. <paramref name="links"/> maps a ledger account to its Stripe
    /// account id.</summary>
    internal static Dictionary<int, FinanceAccountSourceVm> StripeSources(
        IEnumerable<int> stripeLedgerAccounts,
        IReadOnlyDictionary<int, string> links,
        IReadOnlyList<StripeAccountBalance> balances)
    {
        var byAccount = balances.ToDictionary(b => b.AccountId, StringComparer.Ordinal);
        return stripeLedgerAccounts.Distinct().ToDictionary(num => num, num =>
        {
            if (!links.TryGetValue(num, out var accountId))
                return new FinanceAccountSourceVm(null, "/Settings#finance",
                    "No Stripe account is linked to this ledger account. Link it on the Settings page, Finance tab.");
            if (!byAccount.TryGetValue(accountId, out var balance))
                return new FinanceAccountSourceVm(null, "/Stripe",
                    $"The Stripe mirror holds no EUR balance for {accountId}.");
            return new FinanceAccountSourceVm(balance.TotalEur, "/Finance/StripeRecon", ReadAt: balance.SyncedAt,
                Pending: balance.PendingEur);
        });
    }

    /// <summary>The 441 ledger accounts /Finance shows (unarchived, or archived while holding money) plus any already
    /// linked, so a save never drops a link the form didn't render; the Stripe accounts the mirror holds a balance
    /// for; and the stored links. Reads mirrors only.</summary>
    public async Task<(IReadOnlyList<HoldedChartAccountInfo> LedgerAccounts, IReadOnlyList<string> StripeAccounts,
        IReadOnlyDictionary<int, string> Links)> GetStripeLinkSettingsAsync(CancellationToken ct = default)
    {
        var links = await repo.GetStripeLedgerLinksAsync(ct);
        var balances = await holded.GetAccountBalancesAsync(ct);
        var ledger = (await holded.GetChartAsync(ct))
            .Where(a => (IsStripeGateway(a.Number) || links.ContainsKey(a.Number))
                && (!a.Archived || balances.GetValueOrDefault(a.Number) != 0m || links.ContainsKey(a.Number)))
            .ToList();
        var stripeAccounts = (await stripe.GetEurBalancesAsync(ct))
            .Select(b => b.AccountId).Distinct(StringComparer.Ordinal).ToList();
        return (ledger, stripeAccounts, links);
    }

    /// <summary>Blank entries unlink. The stored links become exactly the non-blank ones. Null on success, else why
    /// nothing was saved: a ledger account the form doesn't list, or a Stripe account the mirror doesn't hold (one
    /// already linked stays saveable).</summary>
    public async Task<string?> SaveStripeLinksAsync(
        IReadOnlyDictionary<int, string?> links, CancellationToken ct = default)
    {
        var actorUserId = await financeCaller.RequireFinanceAdminAsync(ct);
        var (ledger, stripeAccounts, current) = await GetStripeLinkSettingsAsync(ct);
        var kept = links.Where(l => !string.IsNullOrWhiteSpace(l.Value))
            .ToDictionary(l => l.Key, l => l.Value!.Trim());
        foreach (var number in links.Keys)
            if (ledger.All(account => account.Number != number))
                return $"Ledger account {number} is not a Stripe ledger account on /Finance.";
        foreach (var (number, account) in kept)
            if (!stripeAccounts.Contains(account, StringComparer.Ordinal)
                && !string.Equals(current.GetValueOrDefault(number), account, StringComparison.Ordinal))
                return $"The Stripe mirror holds no account {account}.";

        await repo.ReplaceStripeLedgerLinksAsync(kept, ct);
        await audit.LogAsync(FinanceAuditActions.FinanceStripeLedgerLinksUpdated, "FinanceStripeLedgerLinks", Guid.Empty,
            kept.Count == 0 ? "Stripe ledger links cleared"
                : "Stripe ledger links: " + string.Join(", ", kept.OrderBy(l => l.Key)
                    .Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Key} → {l.Value}"))),
            actorUserId);
        return null;
    }

    /// <summary>Banks are 570/572, Stripe 441 until it moves. An archived account shows only while it holds money.
    /// Receivables are summed per group: 430 has one sub-account per customer. <paramref name="sources"/> holds the
    /// provider's own balance for the accounts that have one (Pleo, Stripe); the SEPA treasury's ledger account
    /// carries the bank feed's unreconciled count.</summary>
    internal static FinanceLedgerCardsVm BuildLedgerCards(
        IReadOnlyList<HoldedChartAccountInfo> chart,
        IReadOnlyDictionary<int, decimal> balances,
        IReadOnlyList<FinanceTaxFilingVm> filings,
        IReadOnlyDictionary<int, FinanceAccountSourceVm>? sources = null,
        int? bankFeedAccount = null,
        FinanceBankFeedVm? bankFeed = null)
    {
        decimal Balance(int num) => balances.GetValueOrDefault(num);

        List<FinanceAccountLineVm> Accounts(Func<int, bool> match) => [.. chart
            .Where(a => match(a.Number) && (!a.Archived || Balance(a.Number) != 0m))
            .Select(a => new FinanceAccountLineVm(a.Number, a.Name, Balance(a.Number),
                sources?.GetValueOrDefault(a.Number),
                a.Number == bankFeedAccount ? bankFeed : null))];

        var receivables = ReceivableGroups
            .Select(g => new FinanceAccountLineVm(
                int.Parse(g.Prefix, CultureInfo.InvariantCulture),
                g.Name,
                balances.Where(b => Under(b.Key, g.Prefix) && b.Value > 0m).Sum(b => b.Value)))
            .ToList();

        // Raw sign is Σdebit − Σcredit, so a liability's credit balance is negative.
        var taxesOwed = -balances.Where(b => Under(b.Key, "475")).Sum(b => b.Value);

        return new FinanceLedgerCardsVm(
            Accounts(n => Under(n, "570") || Under(n, "572")),
            Accounts(n => Under(n, "441")),
            receivables,
            taxesOwed,
            filings);
    }

    public async Task<TaxFormsVm> GetTaxFormsAsync(int? year, int? quarter, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var today = now.InZone(OrgZone).Date;
        var previous = today.PlusMonths(-3);
        var selectedYear = year ?? Math.Max(2026, previous.Year);
        var selectedQuarter = quarter ?? (selectedYear < previous.Year ? 4 :
            selectedYear > previous.Year ? 1 : (previous.Month - 1) / 3 + 1);
        var from = new LocalDate(selectedYear, selectedQuarter == 0 ? 1 : selectedQuarter * 3 - 2, 1);
        var to = from.PlusMonths(selectedQuarter == 0 ? 12 : 3).PlusDays(-1);
        var sync = await holded.GetLedgerSyncedAtAsync(ct);
        var warnings = new List<string>();
        TaxFormsVm Unavailable(string reason) => new(selectedYear, selectedQuarter, today.Year, from, to, null, sync,
            reason, warnings, TaxWorksheet.Boxes(null, null, null), [], []);

        if (from > today) return Unavailable("This period has not started. Choose an earlier period.");
        if (sync is null) return Unavailable("No ledger sweep has finished. Ask a Finance admin to sync Holded.");
        var lastDay = sync.Value.InZone(OrgZone).Date;
        if (lastDay < from || (to < today && lastDay <= to))
            return Unavailable("The last sweep does not cover this period. Check Holded or choose an earlier period.");
        var through = LocalDate.Min(to, LocalDate.Min(today, lastDay));
        if (through == today || through < to)
            warnings.Add("The period is still open. Figures cover only the last sweep.");
        if (now - sync.Value > Duration.FromHours(36))
            warnings.Add("The nightly ledger sweep is overdue. These are last known amounts.");

        // Account totals include archived, zero-net and chartless postings. The other legs distinguish
        // a tax remittance from an expense, a reverse charge or a credit note.
        var balances = await holded.GetAccountBalancesAsync(ct);
        if (balances.Count == 0) return Unavailable("No entries in the ledger mirror. Check the full Holded sync.");
        var chart = (await holded.GetChartAsync(ct)).ToDictionary(a => a.Number);
        var lines = new List<HoldedLedgerLineInfo>();
        foreach (var (account, balance) in balances)
        {
            var postings = await holded.GetLedgerLinesAsync(account, ct);
            if (postings.Count == 0 || postings.Any(l => l.AccountNum != account) || postings.Sum(l => l.Debit - l.Credit) != balance)
                return Unavailable($"Ledger lines for {account} disagree with the mirror totals. Retry after the sweep.");
            lines.AddRange(postings.Where(l => l.Date.InZone(OrgZone).Date >= from && l.Date.InZone(OrgZone).Date <= through));
        }
        if (sync != await holded.GetLedgerSyncedAtAsync(ct))
            return Unavailable("The ledger changed during this read. Reload the period.");
        if (lines.Count == 0) return Unavailable("No postings in this period. Check coverage before treating it as inactive.");

        foreach (var account in balances.Keys.Union(chart.Keys).Where(TaxWorksheet.IsTax))
        {
            if (!chart.TryGetValue(account, out var item))
                warnings.Add($"Account {account} is missing from the chart. Its journal lines are included.");
            else if (!balances.ContainsKey(account) && item.HoldedBalance != 0m)
                return Unavailable($"Account {account} has a Holded balance but no ledger lines. Check the full sync.");
            else if (balances.GetValueOrDefault(account) != item.HoldedBalance)
                warnings.Add($"Account {account} differs from the Holded chart across the whole ledger. Check missing or unconfirmed lines.");
        }
        var vm = new TaxFormsVm(selectedYear, selectedQuarter, today.Year, from, to, through, sync, null, warnings, [], [], []);
        return TaxWorksheet.Build(vm, lines, chart.Keys.Union(balances.Keys), OrgZone);
    }

    /// <summary>The return each model files next: last quarter's while its deadline has not passed, else the running
    /// quarter's so far.</summary>
    private async Task<IReadOnlyList<FinanceTaxFilingVm>> TaxFilingsAsync(
        IReadOnlyList<HoldedChartAccountInfo> chart, LocalDate today, CancellationToken ct)
    {
        async Task<List<HoldedLedgerLineInfo>> LinesAsync(string prefix)
        {
            var lines = new List<HoldedLedgerLineInfo>();
            foreach (var account in chart.Where(a => Under(a.Number, prefix)))
                lines.AddRange(await holded.GetLedgerLinesAsync(account.Number, ct));
            return lines;
        }

        var vatOut = await LinesAsync("477");
        var vatIn = await LinesAsync("472");
        var irpf = await LinesAsync("4751");
        var settlements = (await LinesAsync("4750")).Concat(await LinesAsync("4700"))
            .Select(l => l.EntryNumber).ToHashSet();
        var bankEntries = (await LinesAsync("570")).Concat(await LinesAsync("572"))
            .Select(l => l.EntryNumber).ToHashSet();

        return
        [
            TaxFiling("303", "VAT return", today, (from, to) => VatDue(vatOut, vatIn, settlements, from, to, OrgZone)),
            TaxFiling("111", "IRPF withholding", today, (from, to) => IrpfDue(irpf, bankEntries, from, to, OrgZone)),
        ];
    }

    /// <summary>Output VAT less input VAT, credit notes netted in. The quarter-end settlement into 4750/4700 is left
    /// out by entry: it zeroes 477 and 472 and would cancel the quarter.</summary>
    internal static decimal VatDue(IEnumerable<HoldedLedgerLineInfo> vatOut, IEnumerable<HoldedLedgerLineInfo> vatIn,
        IReadOnlySet<int> settlementEntries, LocalDate from, LocalDate to, DateTimeZone zone)
    {
        bool Counts(HoldedLedgerLineInfo l) => InRange(l, from, to, zone) && !settlementEntries.Contains(l.EntryNumber);
        return vatOut.Where(Counts).Sum(l => l.Credit - l.Debit) - vatIn.Where(Counts).Sum(l => l.Debit - l.Credit);
    }

    /// <summary>Withholdings less corrections. A debit in an entry that moves a bank account is the payment of an
    /// earlier return, not a correction; a bank-paid payroll entry's withholding credit still counts.</summary>
    internal static decimal IrpfDue(IEnumerable<HoldedLedgerLineInfo> irpf, IReadOnlySet<int> bankEntries,
        LocalDate from, LocalDate to, DateTimeZone zone) =>
        irpf.Where(l => InRange(l, from, to, zone))
            .Sum(l => l.Credit - (bankEntries.Contains(l.EntryNumber) ? 0m : l.Debit));

    private static bool InRange(HoldedLedgerLineInfo line, LocalDate from, LocalDate to, DateTimeZone zone)
    {
        var date = line.Date.InZone(zone).Date;
        return date >= from && date <= to;
    }

    internal static FinanceTaxFilingVm TaxFiling(
        string model, string name, LocalDate today, Func<LocalDate, LocalDate, decimal> amount)
    {
        var currentQuarter = (today.Month - 1) / 3 + 1;
        var (prevYear, prevQuarter) = currentQuarter == 1 ? (today.Year - 1, 4) : (today.Year, currentQuarter - 1);

        var (year, quarter, complete) = DueDate(model, prevYear, prevQuarter) >= today
            ? (prevYear, prevQuarter, true)
            : (today.Year, currentQuarter, false);

        var from = new LocalDate(year, (quarter - 1) * 3 + 1, 1);
        var to = from.PlusMonths(3).PlusDays(-1);
        return new FinanceTaxFilingVm(model, name, year, quarter, DueDate(model, year, quarter),
            amount(from, complete ? to : today), complete);
    }

    /// <summary>The 20th of the month after the quarter; Q4's 303 has until 30 January.</summary>
    private static LocalDate DueDate(string model, int year, int quarter) => quarter == 4
        ? new LocalDate(year + 1, 1, string.Equals(model, "303", StringComparison.Ordinal) ? 30 : 20)
        : new LocalDate(year, quarter * 3 + 1, 20);

    /// <summary>A row bound to any member counts as a member's; unbound rows are suppliers. Debit balances (a
    /// prepayment) are left out: that is not owed by us.</summary>
    internal static FinanceOwedVm BuildOwed(IReadOnlyList<CreditorAccountRow> creditors, decimal? taxesOwed)
    {
        var owing = creditors.Where(r => r.OwedToMember > 0m).ToList();
        var members = owing.Where(r => r.Bindings.Count > 0).ToList();
        var suppliers = owing.Where(r => r.Bindings.Count == 0).ToList();
        return new FinanceOwedVm(
            members.Count,
            members.Sum(r => r.OwedToMember),
            members.Where(r => r.PendingPayoutFileName is not null).Sum(r => r.OwedToMember),
            suppliers.Count,
            suppliers.Sum(r => r.OwedToMember),
            taxesOwed);
    }

    /// <summary>Sent to the bank, not booked and not withdrawn.</summary>
    internal static IReadOnlyList<FinanceSepaTransferVm> BuildSepaInProgress(
        IReadOnlyList<SepaPayoutTransferRow> transfers) => [.. transfers
        .Where(t => !t.IsBooked && !t.IsWithdrawn)
        .Select(t => new FinanceSepaTransferVm(t.UserId, t.FileName, t.GeneratedAt, t.Amount))];

    /// <summary>Ready to pay uses the same service-derived eligibility as the Creditors page and payout planning. An
    /// open transfer either has a Sabadell line paired to it (its own, or one debiting its whole file), so it can be
    /// booked, or is still waiting for one; <paramref name="pairingUnavailable"/> is why that could not be told.</summary>
    internal static FinanceWorkVm BuildWork(
        IReadOnlyList<ExpenseReportDto> queue,
        IReadOnlyList<CreditorAccountRow> creditors,
        ExpenseReconReport recon,
        IReadOnlyList<SepaPayoutTransferRow> transfers,
        string? pairingUnavailable = null)
    {
        var open = transfers.Where(t => !t.IsBooked && !t.IsWithdrawn).ToList();
        // Unpaired rows say nothing about the bank: with any transfer open, the split is unknown, not zero.
        var paired = pairingUnavailable is null || open.Count == 0;
        var withBankLine = open.Count(t => t.CandidateBankMovementId is { Length: > 0 } || t.BatchLine is not null);
        var submitted = queue.Where(r => r.Status == ExpenseReportStatus.Submitted).ToList();
        var endorsed = queue.Where(r => r.Status == ExpenseReportStatus.CoordinatorEndorsed).ToList();
        var ready = creditors
            .Where(r => r.NotPayableReason is null)
            .ToList();
        // The recon and the duplicate-document check see the same doubled purchase from two mirrors: an account the
        // recon already names is not a second problem.
        var reconDuplicateAccounts = recon.Lines
            .Where(l => l.Status == ExpenseReconLineStatus.Duplicated && l.LedgerAccountNum is not null)
            .Select(l => l.LedgerAccountNum!.Value)
            .ToHashSet();
        var duplicates = creditors.Count(r =>
            r.HasDuplicateDocuments == true && !reconDuplicateAccounts.Contains(r.SupplierAccountNum));
        int? reconProblems = recon.IsAvailable ? recon.Totals.Problems : null;

        return new FinanceWorkVm(
            submitted.Count,
            submitted.Min(r => r.SubmittedAt),
            endorsed.Count,
            endorsed.Min(r => r.CoordinatorEndorsedAt),
            ready.Count,
            ready.Sum(r => r.OwedToMember),
            recon.IsAvailable ? recon.Lines.Count(l => l.Status == ExpenseReconLineStatus.Pending) : null,
            paired ? open.Count - withBankLine : null,
            paired ? withBankLine : null,
            reconProblems is { } p ? p + duplicates : null,
            duplicates,
            reconProblems);
    }

    /// <summary>Expense categories only (a negative allocation). Spent is the Holded actual, gross like the budget
    /// pages.</summary>
    internal static FinanceBudgetVm BuildBudget(BudgetYearDetail year, IReadOnlyList<CategoryActualRow> actuals)
    {
        var actualByCategory = actuals.ToDictionary(a => a.BudgetCategoryId, a => Math.Abs(a.Actual));
        // Group priority breaks equal-overage ties in the top-three selector.
        var categories = year.Groups.OrderBy(group => group.SortOrder)
            .SelectMany(g => g.Categories).Where(c => c.AllocatedAmount < 0m).ToList();

        var over = categories
            .Select(c => new FinanceOverBudgetVm(c.Name, actualByCategory.GetValueOrDefault(c.Id) - Math.Abs(c.AllocatedAmount)))
            .Where(o => o.Over > 0m)
            .OrderByDescending(o => o.Over)
            .Take(3)
            .ToList();

        return new FinanceBudgetVm(
            year.Id,
            year.Name,
            categories.Sum(c => Math.Abs(c.AllocatedAmount)),
            categories.Sum(c => actualByCategory.GetValueOrDefault(c.Id)),
            over);
    }

    private static FinanceRunwayVm BuildRunway(CashFlowViewModel plan, LocalDate today)
    {
        var thisMonth = new LocalDate(today.Year, today.Month, 1);
        decimal Spend(LocalDate month) =>
            -plan.Periods.Where(p => p.PeriodStart == month).Sum(p => p.ExpenseTotal);

        return new FinanceRunwayVm(
            Spend(thisMonth),
            Spend(thisMonth.PlusMonths(1)),
            plan.Periods.FirstOrDefault(p => p.FundsExhausted)?.Label);
    }

    private static FinanceIncomeVm BuildIncome(BudgetYearDetail year, BudgetSummaryResult summary, decimal ticketSales) =>
        new(
            ticketSales,
            year.Groups.Where(g => g.IsTicketingGroup)
                .SelectMany(g => g.Categories)
                .Where(c => c.AllocatedAmount > 0m)
                .Sum(c => c.AllocatedAmount),
            summary.TotalIncome);
}
