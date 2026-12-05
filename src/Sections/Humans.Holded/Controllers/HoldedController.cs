using Humans.Finance.Contracts;
using Humans.Holded.Contracts;
using Humans.Holded.Models;
using Humans.Holded.Services;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Holded.Controllers;

[Authorize(Policy = FinancePolicies.Read)]
[Route("Holded")]
internal sealed class HoldedController(
    IUserService userService,
    IHoldedAdminService admin,
    IHoldedService holded,
    ILogger<HoldedController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var summary = await admin.GetSummaryAsync();
        return View(summary with { SyncStates = summary.SyncStates.OrderBy(s => s.Kind, StringComparer.Ordinal).ToList() });
    }

    [HttpGet("Accounts")]
    public async Task<IActionResult> Accounts(
        bool archived = false, bool empty = false, bool mismatched = false)
    {
        var page = await admin.GetAccountsPageAsync(new HoldedAccountsFilter(archived, empty, mismatched));
        return View(page with
        {
            Groups = page.Groups.OrderBy(group => group.Digit)
                .Select(group => group with
                {
                    Accounts = group.Accounts.OrderBy(account => account.Number).ToList(),
                    Subgroups = group.Subgroups.OrderBy(sub => sub.Number)
                        .Select(sub => sub with { Accounts = sub.Accounts.OrderBy(account => account.Number).ToList() })
                        .ToList()
                })
                .ToList()
        });
    }

    [HttpGet("Purchases")]
    public async Task<IActionResult> Purchases()
    {
        var mirror = await holded.GetPurchaseDocumentsAsync();
        return View(mirror with
        {
            Docs = mirror.Docs.OrderByDescending(d => d.Date).ThenBy(d => d.DocNumber, StringComparer.Ordinal).ToList()
        });
    }

    [HttpGet("Calls")]
    public async Task<IActionResult> Calls() =>
        View((await admin.GetCallsByMonthAsync()).OrderBy(m => m.Year).ThenBy(m => m.Month).ToList());

    /// <summary>Any account in the chart. Figures are in the association's point of view (+ money in, − money
    /// out), not Holded's raw debit/credit sign.</summary>
    [HttpGet("Accounts/{number:int}")]
    public async Task<IActionResult> Account(int number)
    {
        var statement = await admin.GetAccountStatementAsync(number);
        if (statement is null) return NotFound();
        return View(statement);
    }

    [HttpGet("Entries/{number:int}")]
    public async Task<IActionResult> Entry(int number)
    {
        var entry = await admin.GetEntryViewAsync(number);
        if (entry is null) return NotFound();
        return View(entry);
    }

    [HttpPost("SyncNow")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncNow()
    {
        var result = await admin.SyncNowAsync();
        if (result.Failed.Count > 0)
            SetError($"Sync failed: {string.Join(" and ", result.Failed)}.");
        else if (result.AllRan)
            SetSuccess("Synced the purchase documents and contacts, and swept the trailing ledger window.");
        else
            SetInfo("A sync was already running, so part of this one was skipped.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("RefreshUsage")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefreshUsage()
    {
        if (await admin.RefreshUsageAsync())
            SetSuccess("Usage refreshed.");
        else
            SetError("Holded did not answer the usage lookup; the last reading stays.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("FullSync")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FullSync()
    {
        try
        {
            if (await holded.SyncLedgerAsync(full: true))
                SetSuccess("Full ledger resync complete — the mirror was rebuilt from inception.");
            else
                SetInfo("A ledger sweep was already running, so the full resync was skipped.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Holded full ledger resync failed");
            SetError("Full resync failed.");
        }
        return RedirectToAction(nameof(Index));
    }
}
