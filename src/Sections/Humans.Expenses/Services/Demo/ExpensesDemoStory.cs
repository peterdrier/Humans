using Humans.Base.Demo;
using Humans.Budget.Contracts;
using Humans.Expenses.Contracts;
using Humans.Expenses.Domain;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;

namespace Humans.Expenses.Services.Demo;

/// <summary>
/// Seven travel claims by cast members, one or two in each place a report can stand: a draft, one sent back by its
/// coordinator, two waiting for review, one endorsed, one approved and one withdrawn. Travel lines need no receipt
/// file, so every claim can be submitted. Books to an active expense account from the Holded mirror, a budget
/// category of the active year when there is one; with none, the report says so and nothing is made. Submitters
/// without an IBAN get a test one. The admin who started the run reviews. Approval queues the Holded push, so the
/// approved claim stays endorsed on a host where Holded is configured.
/// </summary>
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

    private static readonly IReadOnlyList<ClaimSpec> Claims =
    [
        new("draft", 31, Target.Draft, "Site visit in March", new Mileage("Valencia", "Fraga", 280)),
        new("returned", 32, Target.Returned, "Sound check weekend", new PerDiem(PerDiemKind.Overnight, 2)),
        new("submitted-mileage", 33, Target.Submitted, "Build week van run", new Mileage("Barcelona", "Fraga", 320)),
        new("submitted-perdiem", 34, Target.Submitted, "Gate training day", new PerDiem(PerDiemKind.DayTrip, 1)),
        new("endorsed", 36, Target.Endorsed, "Strike crew transport", new Mileage("Zaragoza", "Fraga", 210)),
        new("approved", 37, Target.Approved, "Welfare team meeting", new PerDiem(PerDiemKind.Overnight, 1)),
        new("withdrawn", 38, Target.Withdrawn, "Supplier visit", new Mileage("Madrid", "Fraga", 880)),
    ];

    public DemoStoryKey Key => StoryKey;

    public IReadOnlyList<DemoStoryKey> After => [DemoCast.StoryKey];

    public async Task TellAsync(IDemoWorld world, CancellationToken ct)
    {
        if (await PickAccountAsync(ct) is not { } account)
        {
            world.Report("expenses: no active expense account in the Holded mirror, so no demo claims. Sync Holded, then top up.");
            return;
        }

        var crowd = await world.MadeAsync(DemoCast.HumanKeyPrefix, ct);
        var existing = (await reports.GetAllAsync(ct)).Select(r => r.Id).ToHashSet();
        var approves = !holded.IsConfigured;
        foreach (var spec in Claims)
        {
            if (!crowd.TryGetValue(DemoCast.HumanKey(spec.Human), out var submitter))
                continue;

            var reportId = await world.EnsureAsync(
                ReportKeyPrefix + spec.Slug,
                (id, _) => Task.FromResult(existing.Contains(id)),
                async (_, token) => await CreateAsync(spec, submitter, account, world.ActorUserId, token),
                ct);
            await SettleAsync(spec, reportId, submitter, world.ActorUserId, approves, ct);
        }

        world.Report(approves
            ? "expenses: seven demo claims, one or two in each status."
            : "expenses: seven demo claims; the one meant to be approved stays endorsed, because approving pushes it to the real Holded books.");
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
                case ExpenseReportStatus.Approved:
                    await world.MarkLeftBehindAsync(key, "an approved report is final", ct);
                    break;
                default:
                    await world.MarkLeftBehindAsync(key, "a draft has no action that ends it", ct);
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
        ClaimSpec spec, Guid reportId, Guid submitter, Guid adminId, bool approves, CancellationToken ct)
    {
        var report = await ReadAsync(submitter, reportId, ct);
        if (report is null)
            return;

        if (report.Lines.Count == 0)
        {
            Check(spec, spec.Line switch
            {
                Mileage m => await reports.AddMileageLineCoreAsync(reportId, adminId, m.From, m.To, m.Km, ct),
                PerDiem p => await reports.AddPerDiemLineCoreAsync(reportId, adminId, p.Kind, p.Days, null, ct),
                _ => throw new InvalidOperationException($"Unknown demo line on '{spec.Slug}'."),
            });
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
                Target.Endorsed or Target.Approved => await review.CoordinatorEndorseCoreAsync(reportId, adminId, null, ct),
                _ => ExpenseMutationResult.Success,
            });
            report = await ReadAsync(submitter, reportId, ct);
        }

        if (spec.Target == Target.Approved && approves && report?.Status == ExpenseReportStatus.CoordinatorEndorsed)
            Check(spec, await review.ApproveCoreAsync(reportId, adminId, null, null, ct));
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

    private enum Target { Draft, Returned, Submitted, Endorsed, Approved, Withdrawn }

    private abstract record DemoLine;

    private sealed record Mileage(string From, string To, decimal Km) : DemoLine;

    private sealed record PerDiem(PerDiemKind Kind, int Days) : DemoLine;

    private sealed record ClaimSpec(string Slug, int Human, Target Target, string Subject, DemoLine Line);
}
