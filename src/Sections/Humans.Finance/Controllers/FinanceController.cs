using Humans.Base.Interfaces;
using System.Globalization;
using System.Text;
using Humans.Expenses.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Jobs;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NodaTime;
using Humans.Users.Contracts;

namespace Humans.Finance.Controllers;

[Authorize(Policy = FinancePolicies.Read)]
[Route("Finance")]
internal sealed class FinanceController(
    IOrgTimeZone orgTimeZone,
    IUserService userService,
    IFinanceService finance,
    IFinanceAdminService holdedConnector,
    IHoldedService holded,
    IExpenseReportService expenseReports,
    CashFlowService cashFlow,
    FinanceOverviewService overview,
    FinanceTodoService todo,
    PleoBooking pleoBooking,
    PleoBookingRunner pleoRunner,
    SepaBookingRunner sepaRunner,
    ICronRunNow cron,
    ILogger<FinanceController> logger) : HumansControllerBase(userService)
{
    private DateTimeZone OrgZone => orgTimeZone.Zone;

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        return View(await overview.GetAsync());
    }

    /// <summary>Mirrors only; every item is fixed on the page it links to.</summary>
    [HttpGet("ToDo")]
    public async Task<IActionResult> ToDo(int? year)
    {
        if (year is < MinReconYear or > MaxReconYear) return BadRequest();
        return View(await todo.GetAsync(year));
    }

    /// <summary>The amount is parsed invariantly, not model-bound, so "466,70" is refused rather than read as 46670.</summary>
    [HttpPost("ToDo/Items")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddToDoItem(string? text, string? amount, int? year)
    {
        decimal? parsed = null;
        if (!string.IsNullOrWhiteSpace(amount))
        {
            if (!decimal.TryParse(amount.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value))
            {
                SetError("Write the amount with a dot for decimals and no thousands separator, for example 1234.56.");
                return RedirectToAction(nameof(ToDo), new { year });
            }
            parsed = value;
        }
        if (await todo.AddManualItemAsync(text ?? "", parsed) is { } refusal)
            SetError(refusal);
        else
            SetSuccess("Item added.");
        return RedirectToAction(nameof(ToDo), new { year });
    }

    [HttpPost("ToDo/Items/{id:guid}/Done")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkToDoItemDone(Guid id, int? year)
    {
        if (await todo.MarkManualItemDoneAsync(id))
            SetSuccess("Marked done.");
        else
            SetError("That item is already done.");
        return RedirectToAction(nameof(ToDo), new { year });
    }

    [HttpGet("TaxForms")]
    public async Task<IActionResult> TaxForms(int? year, int? quarter, CancellationToken ct)
    {
        if (!ModelState.IsValid || year is < 2026 or > 9998 || quarter is < 0 or > 4)
        {
            SetError("Invalid tax period. Showing the default period. Choose a year from 2026 and a quarter or the whole year.");
            return RedirectToAction(nameof(TaxForms));
        }
        return View(await overview.GetTaxFormsAsync(year, quarter, ct));
    }

    [HttpGet("Pleo")]
    public async Task<IActionResult> Pleo()
    {
        ViewBag.PleoRunning = pleoRunner.IsRunning;
        return View(await pleoBooking.GetReconcileAsync());
    }

    /// <summary>Starts a run off the request and comes straight back; the page follows its progress.</summary>
    [HttpPost("Pleo/Book")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public IActionResult BookPleo([BindRequired] string batch) => StartPleoRun(PleoRunKind.Book, batch);

    [HttpPost("Pleo/Receipts")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public IActionResult AttachPleoReceipts() => StartPleoRun(PleoRunKind.Receipts, "all");

    [HttpPost("Pleo/Corrections")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public IActionResult CorrectPleo([BindRequired] string batch) => StartPleoRun(PleoRunKind.Corrections, batch);

    private IActionResult StartPleoRun(PleoRunKind kind, string batch)
    {
        int? limit = batch switch { "1" => 1, "10" => 10, "50" => 50, "all" => null, _ => 0 };
        if (!ModelState.IsValid || limit == 0) return BadRequest();
        if (pleoRunner.TryStart(kind, limit, CurrentUserId))
            SetSuccess("Started.");
        else
            SetError("A Pleo run is already going; nothing more was started.");
        return RedirectToAction(nameof(Pleo));
    }

    /// <summary>Posted from the Finance tab on /Settings.</summary>
    [HttpPost("PleoSettings")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePleoSettings(string? contactId, string? treasuryId)
    {
        await pleoBooking.SaveSettingsAsync(contactId, treasuryId);
        SetSuccess("Pleo settings saved.");
        return Redirect("/Settings#finance");
    }

    /// <summary>Posted from the Finance tab on /Settings.</summary>
    [HttpPost("StripeLinks")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStripeLinks(List<FinanceStripeLinkInput> rows)
    {
        if (rows.GroupBy(r => r.LedgerAccountNum).Any(g => g.Count() > 1)) return BadRequest();
        if (await overview.SaveStripeLinksAsync(
                rows.ToDictionary(r => r.LedgerAccountNum, r => r.StripeAccountId)) is { } refusal)
            SetError(refusal);
        else
            SetSuccess("Stripe links saved.");
        return Redirect("/Settings#finance");
    }

    [HttpGet("Statements")]
    public async Task<IActionResult> Statements(LocalDate? from, LocalDate? to,
        StatementMode mode = StatementMode.Standard, StatementReport report = StatementReport.Balance, string? period = null)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(mode) || !Enum.IsDefined(report))
        {
            SetError("Choose a statement and valid dates. Shared links use dates such as 2026-01-31.");
            return RedirectToAction(nameof(Statements), new
            {
                mode = Enum.IsDefined(mode) ? mode : StatementMode.Standard,
                report = Enum.IsDefined(report) ? report : StatementReport.Balance,
                period,
            });
        }
        int? year = null;
        if (period is "ytd")
            from = to = null;
        else if (period is not (null or "custom"))
        {
            if (period.Length != 4 || !int.TryParse(period, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
            {
                SetError("Choose a ledger year, year to date or custom dates.");
                return RedirectToAction(nameof(Statements), new { mode, report });
            }
            year = parsed;
        }
        return View(await overview.GetStatementsAsync(from, to, mode, report, year, period is "custom"));
    }

    [HttpGet("CashFlow")]
    public async Task<IActionResult> CashFlow(string period = "monthly")
    {
        var model = await cashFlow.GetActiveYearCashFlowAsync(period);
        if (model is not null) return View(model);
        SetInfo("No active budget year.");
        return RedirectToAction("Index", "BudgetAdmin");
    }

    [HttpGet("HoldedAccounts")]
    public async Task<IActionResult> HoldedAccounts(int blockStart = 62900100)
    {
        var plan = await holdedConnector.GetProvisioningPlanAsync(blockStart);
        ViewBag.BlockStart = blockStart;
        ViewBag.ManagedAccounts = (await holdedConnector.GetManagedAccountsAsync())
            .OrderBy(m => m.AccountNumber).ToList();
        return View(plan);
    }

    [HttpPost("HoldedAccounts/Provision")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProvisionHoldedAccounts([BindRequired] int blockStart, [BindRequired] bool addAll)
    {
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed Holded provisioning form for actor {ActorUserId}", CurrentUserId);
            return BadRequest(ModelState);
        }
        var n = await holdedConnector.ProvisionAsync(blockStart, addAll);
        SetSuccess($"Provisioned {n} Holded account(s).");
        return RedirectToAction(nameof(HoldedAccounts), new { blockStart });
    }

    [HttpGet("HoldedUnmatched")]
    public async Task<IActionResult> HoldedUnmatched()
        => View((await finance.GetUnmatchedAsync()).OrderByDescending(d => d.Date).ToList());

    [HttpGet("Creditors")]
    public async Task<IActionResult> Creditors(string? sort, string? dir)
    {
        var (rows, unresolved, unavailable) = await finance.ListCreditorAccountsAsync();
        var recon = await finance.GetExpenseReconAsync(null);

        var names = new Dictionary<Guid, string>();
        var boundIds = rows.SelectMany(r => r.Bindings).Select(b => b.UserId)
            .Concat(unresolved.Select(b => b.UserId))
            .Distinct().ToList();
        if (boundIds.Count > 0)
            foreach (var kv in await UserService.GetUserInfosAsync(boundIds))
                names[kv.Key] = kv.Value.BurnerName;

        // Display only: shown inverted, so positive is owed to the member. The contract row keeps Holded's
        // Σdebit − Σcredit.
        var vms = rows
            .Select(r => new CreditorAccountRowVm(
                r.SupplierAccountNum, r.Name, r.Balance is { } bal ? -bal : null,
                [.. r.Bindings.OrderBy(b => b.CreatedAt).Select(b => new CreditorBindingVm(
                    b.UserId,
                    names.TryGetValue(b.UserId, out var nm) ? nm : b.UserId.ToString(),
                    b.Source.ToString(),
                    b.SupplierAccountNum is { } stored && stored != r.SupplierAccountNum ? stored : null))],
                r.IbanMasked,
                r.OpenDocumentCount,
                r.PendingPayoutFileName,
                r.HasDuplicateDocuments,
                CreditorMatchVm.For(recon, r.SupplierAccountNum), r.NotPayableReason))
            .ToList();

        var sortBy = sort is "name" or "balance" or "member" or "opendocs" ? sort : "account";
        var sortDir = string.Equals(dir, "desc", StringComparison.Ordinal) ? "desc" : "asc";
        var accounts = SortCreditorRows(vms, sortBy, sortDir);

        var unresolvedVm = unresolved
            .OrderBy(b => b.CreatedAt)
            .Select(b => new CreditorBindingVm(
                b.UserId,
                names.TryGetValue(b.UserId, out var nm) ? nm : b.UserId.ToString(),
                b.Source.ToString()))
            .ToList();

        return View(new CreditorsPageVm(
            accounts, unresolvedVm, sortBy, sortDir, holdedConnector.GetSepaPayoutSettings(),
            recon.IsAvailable ? recon.Totals.Problems : null, recon.Totals.Warnings, unavailable));
    }

    /// <summary>Local mirrors only; fixes stay on the pages it links to.</summary>
    [HttpGet("ExpenseRecon")]
    public async Task<IActionResult> ExpenseRecon(int? year)
        => View(await finance.GetExpenseReconAsync(year));

    /// <summary>Mirrors only; it names candidates and never picks or writes. Fixes are made in Holded.</summary>
    [HttpGet("SupplierRecon")]
    public async Task<IActionResult> SupplierRecon(int? year)
    {
        if (year is < MinReconYear or > MaxReconYear) return BadRequest();
        return View(await overview.GetSupplierReconAsync(year));
    }

    /// <summary>Mirrors only; nothing is matched in Holded.</summary>
    [HttpGet("StripeRecon")]
    public async Task<IActionResult> StripeRecon(int? year)
    {
        if (year is < MinReconYear or > MaxReconYear) return BadRequest();
        return View(await overview.GetStripeReconAsync(year));
    }

    private const int MinReconYear = 2000;
    private const int MaxReconYear = 2100;

    /// <summary>The "are you sure" step: the same refusals as generation, nothing written. Posted, not linked, because
    /// the selection is a form.</summary>
    [HttpPost("Sepa/Review")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReviewSepa(
        int[] selected, Dictionary<int, string> amounts, string maxPerTransfer)
    {
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed SEPA payout selection for actor {ActorUserId}", CurrentUserId);
            return BadRequest(ModelState);
        }
        if (ParseSepaForm(selected, amounts, maxPerTransfer) is not (var picked, var cap))
            return RedirectToAction(nameof(Creditors));

        var preview = await holdedConnector.PreviewSepaPayoutAsync(picked, cap);
        if (!preview.Succeeded)
        {
            SetError(preview.ErrorMessage!);
            return RedirectToAction(nameof(Creditors));
        }

        var paid = preview.Lines.Select(l => l.SupplierAccountNum).ToHashSet();
        var recon = await finance.GetExpenseReconAsync(null);
        var matches = paid
            .Select(account => (Account: account, Match: CreditorMatchVm.For(recon, account)))
            .Where(x => x.Match is not null)
            .ToDictionary(x => x.Account, x => x.Match!);
        return View("SepaReview", new SepaReviewVm(preview.Lines, matches, cap));
    }

    /// <summary>Streams a pain.001.001.09 file. All-or-nothing: one bad amount refuses the batch, so the treasurer
    /// never uploads half of one.</summary>
    [HttpPost("Sepa/Generate")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateSepa(
        int[] selected, Dictionary<int, string> amounts, string maxPerTransfer)
    {
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed SEPA payout selection for actor {ActorUserId}", CurrentUserId);
            return BadRequest(ModelState);
        }
        if (ParseSepaForm(selected, amounts, maxPerTransfer) is not (var picked, var cap))
            return RedirectToAction(nameof(Creditors));

        var result = await holdedConnector.GenerateSepaPayoutAsync(picked, cap);
        if (!result.Succeeded)
        {
            SetError(result.ErrorMessage!);
            return RedirectToAction(nameof(Creditors));
        }

        return File(Encoding.UTF8.GetBytes(result.Xml!), "application/xml", result.FileName);
    }

    /// <summary>Null, with the error set, when the cap is unusable.</summary>
    private (List<SepaPayoutSelection> Picked, decimal Cap)? ParseSepaForm(
        int[] selected, Dictionary<int, string> amounts, string maxPerTransfer)
    {
        // Parsed invariantly like the amounts below. The posted value is authoritative; Sepa:MaxPayoutPerTransfer is
        // only the prefill. Grouping is forbidden so a comma decimal cannot silently become a larger amount.
        if (!decimal.TryParse(maxPerTransfer, NumberStyles.Float, CultureInfo.InvariantCulture, out var cap)
            || cap <= 0m)
        {
            SetError("The per-transfer cap must be a positive amount.");
            return null;
        }

        // A checkbox posts only when ticked, so `selected` is the batch, keyed like the amount boxes. Parsed
        // invariantly, not model-bound: `<input type="number">` posts "12.34", which a comma-decimal culture reads as
        // 1234. A missing or unparseable amount stays 0 and is refused.
        var picked = selected
            .Select(num => new SepaPayoutSelection(
                num,
                amounts.TryGetValue(num, out var raw)
                && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
                    ? amount
                    : 0m))
            .ToList();
        return (picked, cap);
    }

    /// <summary>Newest file first.</summary>
    [HttpGet("Sepa")]
    public async Task<IActionResult> Sepa(
int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        var (rows, unavailable, unmatched, bankFeedError, bankFeedSyncedAt) =
            await holdedConnector.GetSepaPayoutsAsync(days);

        var names = new Dictionary<Guid, string>();
        var ids = rows.Select(r => r.UserId).Distinct().ToList();
        if (ids.Count > 0)
            foreach (var kv in await UserService.GetUserInfosAsync(ids))
                names[kv.Key] = kv.Value.BurnerName;

        string Name(Guid? id) =>
            id is { } g && names.TryGetValue(g, out var nm) ? nm : id?.ToString() ?? "—";

        var files = rows
            .GroupBy(r => r.FileId)
            .Select(g => new SepaPayoutFileVm(
                g.Key,
                g.First().FileName,
                g.First().GeneratedAt,
                g.First().GeneratedByUserId,
                [.. g.OrderBy(r => r.SupplierAccountNum).Select(r => new SepaTransferVm(r, Name(r.UserId)))],
                g.First().BatchLine))
            .OrderByDescending(f => f.GeneratedAt)
            .ToList();

        return View(new SepaPayoutsPageVm(files, unavailable, unmatched, bankFeedError, bankFeedSyncedAt, days, sepaRunner.Run));
    }

    /// <summary>Starts the booking off the request and comes straight back; the page follows it.</summary>
    [HttpPost("Sepa/Book")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BookSepaTransfer(
        [BindRequired] Guid transferId, [BindRequired] string bankMovementId,
        int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        if (!ModelState.IsValid) return MalformedMutation();

        StartSepaBooking(sepaRunner.TryBookTransfer(transferId, bankMovementId, days, CurrentUserId));
        return RedirectToAction(nameof(Sepa), new { days });
    }

    /// <summary>For a transfer the bank cancelled by hand before execution.</summary>
    [HttpPost("Sepa/Withdraw")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WithdrawSepaTransfer(
        [BindRequired] Guid transferId, int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        if (!ModelState.IsValid) return MalformedMutation();

        var result = await holdedConnector.WithdrawSepaTransferAsync(transferId);
        if (result.Succeeded) SetSuccess(result.Message); else SetError(result.Message);

        return RedirectToAction(nameof(Sepa), new { days });
    }

    /// <summary>For a file the bank rejected whole.</summary>
    [HttpPost("Sepa/CancelFile")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelSepaFile(
        [BindRequired] Guid fileId, int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        if (!ModelState.IsValid) return MalformedMutation();

        var result = await holdedConnector.CancelSepaFileAsync(fileId);
        if (result.Succeeded) SetSuccess(result.Message); else SetError(result.Message);

        return RedirectToAction(nameof(Sepa), new { days });
    }

    /// <summary>Dry run from live Holded reads; nothing is written.</summary>
    [HttpGet("HoldedDuplicates")]
    public async Task<IActionResult> HoldedDuplicates()
    {
        var plan = await holdedConnector.GetHoldedDuplicatesAsync();
        return View(plan);
    }

    [HttpPost("HoldedDuplicates/Apply")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyHoldedDuplicates()
    {
        var result = await holdedConnector.RemoveHoldedDuplicatesAsync();
        return View("HoldedDuplicatesApplied", result);
    }

    /// <summary>Books a whole file against the one Sabadell line the bank debited it as.</summary>
    [HttpPost("Sepa/BookFile")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BookSepaFile(
        [BindRequired] Guid fileId, [BindRequired] string bankMovementId,
        int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        if (!ModelState.IsValid) return MalformedMutation();

        StartSepaBooking(sepaRunner.TryBookFile(fileId, bankMovementId, days, CurrentUserId));
        return RedirectToAction(nameof(Sepa), new { days });
    }

    /// <summary>For a file whose every unbooked transfer is matched to its own Sabadell line.</summary>
    [HttpPost("Sepa/BookMatches")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BookSepaFileMatches(
        [BindRequired] Guid fileId, int days = IFinanceAdminService.DefaultSepaMatchToleranceDays)
    {
        if (!ModelState.IsValid) return MalformedMutation();

        StartSepaBooking(sepaRunner.TryBookFileMatches(fileId, days, CurrentUserId));
        return RedirectToAction(nameof(Sepa), new { days });
    }

    private void StartSepaBooking(bool started)
    {
        if (!started)
            SetError("A booking is already running; nothing more was started.");
    }

    private BadRequestObjectResult MalformedMutation()
    {
        logger.LogWarning("Rejected malformed Finance {Action} form for actor {ActorUserId}",
            ControllerContext.ActionDescriptor.ActionName, CurrentUserId);
        return BadRequest(ModelState);
    }

    /// <summary>Ties resolve on the account number so the order is stable across reloads.</summary>
    private static List<CreditorAccountRowVm> SortCreditorRows(
        IReadOnlyList<CreditorAccountRowVm> rows, string sortBy, string sortDir)
    {
        Func<CreditorAccountRowVm, IComparable> key = sortBy switch
        {
            "name" => r => r.Name.ToUpperInvariant(),
            "balance" => r => r.Balance ?? 0m,
            "opendocs" => r => r.OpenDocs ?? -1,
            "member" => r => r.MemberSortKey,
            _ => r => r.SupplierAccountNum,
        };

        var ordered = string.Equals(sortDir, "desc", StringComparison.Ordinal)
            ? rows.OrderByDescending(key)
            : rows.OrderBy(key);
        return [.. ordered.ThenBy(r => r.SupplierAccountNum)];
    }

    [HttpGet("Creditors/{accountNum:int}")]
    public async Task<IActionResult> CreditorStatement(int accountNum)
    {
        var ledger = await finance.GetCreditorLedgerAsync(accountNum);
        if (ledger is null) return NotFound();

        // The running balance is the service's; the page shows newest activity first.
        var memberName = string.IsNullOrWhiteSpace(ledger.Contact?.Name) ? "member" : ledger.Contact.Name;
        var lines = StatementRows(ledger.Lines, memberName)
            .OrderByDescending(r => r.Line.Date)
            .ThenByDescending(r => r.Line.EntryNumber)
            .ThenBy(r => r.Line.Line)
            .ToList();
        var recon = await finance.GetExpenseReconAsync(null);
        var reports = CreditorStatementVm.ReportsFor(
            await expenseReports.GetReviewQueueAsync(), recon, accountNum);
        var (transfers, _) = await finance.GetSepaTransfersAsync();
        var sepa = transfers
            .Where(t => t.SupplierAccountNum == accountNum)
            .OrderByDescending(t => t.GeneratedAt)
            .ToList();
        return View(new CreditorStatementVm(
            ledger, lines, reports, CreditorMatchVm.For(recon, accountNum), recon.UnavailableReason, sepa));
    }

    // Holded books one transfer as a payment line per purchase it settles. We pay a member at most once a day, so
    // consecutive same-day, same-direction payment lines are one transfer and show as one row; requiring them to be
    // consecutive keeps each row's running balance true.
    private List<CreditorStatementLineVm> StatementRows(IEnumerable<CreditorLedgerLine> lines, string memberName)
    {
        var groups = new List<List<CreditorLedgerLine>>();
        foreach (var line in lines.OrderBy(l => l.Date).ThenBy(l => l.EntryNumber).ThenBy(l => l.Line))
        {
            var last = groups.Count > 0 ? groups[^1][^1] : null;
            if (last is not null && IsPayment(line) && IsPayment(last)
                && line.Date.InZone(OrgZone).Date == last.Date.InZone(OrgZone).Date
                && line.Debit > 0 == last.Debit > 0)
                groups[^1].Add(line);
            else
                groups.Add([line]);
        }
        return [.. groups.Select(g => new CreditorStatementLineVm(g, StatementDescription(g, memberName)))];
    }

    private static bool IsPayment(CreditorLedgerLine line) =>
        string.Equals(line.Type, "payment", StringComparison.OrdinalIgnoreCase);

    // Holded labels a payment with the purchase it settles, which reads like a second purchase.
    private static string? StatementDescription(List<CreditorLedgerLine> group, string memberName)
    {
        var line = group[0];
        if (!IsPayment(line))
            return line.Description;
        var description = line.Debit > 0
            ? $"Payment: NCA → {memberName}"
            : $"Payment: {memberName} → NCA";
        return group.Count > 1 ? $"{description} ({group.Count} purchases)" : description;
    }

    [HttpPost("Creditors/Bind")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BindCreditor([BindRequired] Guid userId, [BindRequired] int supplierAccountNum, string? returnUrl)
    {
        if (!ModelState.IsValid) return MalformedMutation();
        var result = await holdedConnector.SetCreditorContactAsync(userId, supplierAccountNum);
        if (result.Succeeded)
            SetSuccess($"Bound member to creditor account {supplierAccountNum}.");
        else
            SetError(result.ErrorMessage ?? $"Could not bind account {supplierAccountNum}.");

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);
        return RedirectToAction(nameof(Creditors));
    }

    /// <summary>Runs the nightly creditor link check now, off the request.</summary>
    [HttpPost("Creditors/LinkCheck")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public IActionResult RunCreditorLinkCheck()
    {
        cron.Run<CreditorLinkCheckJob>(CreditorLinkCheckJob.JobId, (job, ct) => job.ExecuteAsync(ct));
        SetSuccess("Link check started. Reload in a minute to see what it flagged; updates and drift are in the audit log.");
        return RedirectToAction(nameof(Creditors));
    }

    [HttpPost("Creditors/Unbind")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnbindCreditor([BindRequired] Guid userId, string? returnUrl)
    {
        if (!ModelState.IsValid) return MalformedMutation();
        if (await holdedConnector.ClearCreditorContactAsync(userId))
            SetSuccess("Cleared the member's creditor account binding.");
        else
            SetError("That member has no creditor account binding to clear.");

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);
        return RedirectToAction(nameof(Creditors));
    }

    [HttpPost("HoldedSync/Run")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunHoldedSync()
    {
        if (await holded.SyncPurchaseDocumentsAsync())
            SetSuccess("Synced the purchase documents from Holded.");
        else
            SetInfo("A purchase-document sync was already running, so this one was skipped.");
        return RedirectToAction(nameof(HoldedUnmatched));
    }
}
