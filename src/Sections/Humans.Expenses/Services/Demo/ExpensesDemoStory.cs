using Humans.Base.Demo;
using Humans.Budget.Contracts;
using Humans.Expenses.Contracts;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;

namespace Humans.Expenses.Services.Demo;

/// <summary>
/// Six claims by cast members: a draft, one sent back by its coordinator, two waiting for review, one endorsed and one
/// withdrawn. Each has one receipt line with a small demo receipt file, so every claim can be submitted. Books to an active expense
/// account from the Holded mirror, a budget category of the active year when there is one; with none, the report says
/// so and nothing is made. Submitters without an IBAN get a test one. The admin who started the run reviews.
/// </summary>
/// <remarks>
/// Holded has no test company: every key reaches the real books. So the story makes nothing on a host with a Holded
/// key, and never approves, because approval is the only step that queues a report for Holded. Keep it that way.
/// </remarks>
internal sealed class ExpensesDemoStory(
    ExpenseReportService reports,
    ExpenseReviewService review,
    IFinanceService finance,
    IBudgetService budget,
    IHoldedService holded) : IDemoStory
{
    private const string ReportKeyPrefix = "expenses:report:";

    private static readonly DemoStoryKey StoryKey = new("expenses");

    // A published example IBAN with a valid checksum.
    private const string DemoIban = "ES9121000418450200051332";

    private static readonly byte[] DemoReceipt = "%PDF-1.4\n% Humans demo receipt\n%%EOF\n"u8.ToArray();

    private static readonly IReadOnlyList<ClaimSpec> Claims =
    [
        new("draft", 31, Target.Draft, "Site visit in March", new("Train Valencia to Fraga", 42.80m)),
        new("returned", 32, Target.Returned, "Sound check weekend", new("Hostel, two nights", 96.00m)),
        new("submitted-van", 33, Target.Submitted, "Build week van run", new("Van fuel", 118.45m)),
        new("submitted-meals", 34, Target.Submitted, "Gate training day", new("Lunch for the trainers", 64.20m)),
        new("endorsed", 36, Target.Endorsed, "Strike crew transport", new("Minibus hire", 210.00m)),
        new("withdrawn", 38, Target.Withdrawn, "Supplier visit", new("Train Madrid to Fraga", 88.30m)),
    ];

    public DemoStoryKey Key => StoryKey;

    public IReadOnlyList<DemoStoryKey> After => [DemoCast.StoryKey];

    public async Task TellAsync(IDemoWorld world, CancellationToken ct)
    {
        if (holded.IsConfigured)
        {
            world.Report("expenses: this host has a Holded key, and Holded has no test company, so no demo claims.");
            return;
        }

        if (await PickAccountAsync(ct) is not { } account)
        {
            world.Report("expenses: no active expense account in the Holded mirror, so no demo claims.");
            return;
        }

        var crowd = await world.MadeAsync(DemoCast.HumanKeyPrefix, ct);
        var existing = (await reports.GetAllAsync(ct)).Select(r => r.Id).ToHashSet();
        foreach (var spec in Claims)
        {
            if (!crowd.TryGetValue(DemoCast.HumanKey(spec.Human), out var submitter))
                continue;

            var reportId = await world.EnsureAsync(
                ReportKeyPrefix + spec.Slug,
                (id, _) => Task.FromResult(existing.Contains(id)),
                async (_, token) => await CreateAsync(spec, submitter, account, world.ActorUserId, token),
                ct);
            await SettleAsync(spec, reportId, submitter, world.ActorUserId, ct);
        }

        world.Report("expenses: six demo claims, none approved.");
    }

    public async Task RetireAsync(IDemoWorld world, CancellationToken ct)
    {
        var all = (await reports.GetAllAsync(ct)).ToDictionary(r => r.Id);
        foreach (var (key, reportId) in await world.MadeAsync(ReportKeyPrefix, ct))
        {
            if (!all.TryGetValue(reportId, out var report) || report.Status == ExpenseReportStatus.Withdrawn)
            {
                await world.MarkRetiredAsync(key, ct);
                continue;
            }

            switch (report.Status)
            {
                case ExpenseReportStatus.Submitted or ExpenseReportStatus.CoordinatorEndorsed:
                    var withdrawn = await reports.WithdrawCoreAsync(reportId, report.SubmitterUserId, ct);
                    if (withdrawn.Succeeded)
                        await world.MarkRetiredAsync(key, ct);
                    else
                        await world.MarkLeftBehindAsync(key, $"withdraw refused: {Describe(withdrawn)}", ct);
                    break;
                default:
                    await world.MarkLeftBehindAsync(key, $"no action ends a {report.Status} report", ct);
                    break;
            }
        }
    }

    /// <summary>A budget category of the active year first, so the coordinator queue shows the claims.</summary>
    private async Task<int?> PickAccountAsync(CancellationToken ct)
    {
        var hasActiveYear = await budget.GetActiveYearAsync(ct) is not null;
        var candidates = (await finance.ListExpenseAccountsAsync(activeOnly: true, ct))
            .Where(a => hasActiveYear || !a.IsBudgetCategory)
            .OrderByDescending(a => a.IsBudgetCategory);
        foreach (var account in candidates)
        {
            var (booking, _) = await reports.ResolveBookingAsync(account.AccountNum, pinnedYearId: null, ct);
            if (booking is not null)
                return account.AccountNum;
        }
        return null;
    }

    private async Task<Guid> CreateAsync(ClaimSpec spec, Guid submitter, int account, Guid actorUserId, CancellationToken ct)
    {
        var created = await reports.CreateDraftCoreAsync(submitter, actorUserId, account, spec.Subject, null, ct);
        return created.ReportId
            ?? throw new InvalidOperationException($"Could not make demo claim '{spec.Slug}': {Describe(created.Error)}");
    }

    /// <summary>Walks the claim forward from wherever it stands, so a cut-off run is finished by the next.</summary>
    private async Task SettleAsync(
        ClaimSpec spec, Guid reportId, Guid submitter, Guid adminId, CancellationToken ct)
    {
        var report = await ReadAsync(submitter, reportId, ct);
        if (report is null)
            return;

        if (report.Lines.Count == 0)
        {
            using var receipt = new MemoryStream(DemoReceipt);
            var added = await reports.AddLineCoreAsync(
                reportId, adminId, [ExpenseReportStatus.Draft], spec.Line.Description, spec.Line.Amount,
                file: new ExpenseFileUpload("receipt.pdf", "application/pdf", receipt), ct: ct);
            if (!added.Succeeded)
                throw new InvalidOperationException($"Demo claim '{spec.Slug}' was refused: {Describe(added.Error)}");
        }

        if (spec.Target == Target.Draft || report.LastRejectionReason is not null)
            return;

        if (report.Status == ExpenseReportStatus.Draft)
        {
            if (await finance.GetIbanAsync(submitter, ct) is not { Length: > 0 })
            {
                var iban = await reports.SaveSubmitterIbanCoreAsync(report, adminId, DemoIban, ct);
                if (!iban.Succeeded)
                    throw new InvalidOperationException($"Could not give demo claim '{spec.Slug}' an IBAN: {iban.MessageKey}");
            }
            Check(spec, await reports.SubmitCoreAsync(reportId, adminId, ct));
            report = await ReadAsync(submitter, reportId, ct);
        }

        if (report?.Status == ExpenseReportStatus.Submitted)
        {
            Check(spec, spec.Target switch
            {
                Target.Returned => await review.CoordinatorRejectCoreAsync(
                    reportId, adminId, "Please split the trip into one line per day.", ct),
                Target.Withdrawn => await reports.WithdrawCoreAsync(reportId, submitter, ct),
                Target.Endorsed => await review.CoordinatorEndorseCoreAsync(reportId, adminId, null, ct),
                _ => ExpenseMutationResult.Success,
            });
        }
    }

    private async Task<ExpenseReportDto?> ReadAsync(Guid submitter, Guid reportId, CancellationToken ct) =>
        (await reports.GetForSubmitterAsync(submitter, ct)).FirstOrDefault(r => r.Id == reportId);

    private static void Check(ClaimSpec spec, ExpenseMutationResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Demo claim '{spec.Slug}' was refused: {Describe(result.Error)}");
    }

    private static string Describe(ExpenseMutationResult result) => Describe(result.Error);

    private static string Describe(ExpenseError? error) =>
        error?.OperatorMessage ?? error?.ResourceKey ?? "no reason given";

    private enum Target { Draft, Returned, Submitted, Endorsed, Withdrawn }

    private sealed record DemoLine(string Description, decimal Amount);

    private sealed record ClaimSpec(string Slug, int Human, Target Target, string Subject, DemoLine Line);
}
