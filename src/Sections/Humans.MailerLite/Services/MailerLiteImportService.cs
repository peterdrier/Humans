using Humans.Base.Helpers;
using Humans.Email.Contracts;
using Humans.Audit.Contracts;
using Humans.MailerLite.Data;
using Humans.MailerLite.Domain;
using Humans.MailerLite.Services.Dtos;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.MailerLite.Services;

internal sealed class MailerLiteImportService(
    IMailerLiteService ml,
    IUserEmailService userEmails,
    IUserService users,
    IAccountProvisioningService provisioning,
    ICommunicationPreferenceService prefs,
    ICommunicationPreferenceWrite prefWrite,
    IAuditLogService audit,
    IMailerLiteRepository repository,
    IClock clock,
    MailerLiteCaller caller,
    ILogger<MailerLiteImportService> logger) : IMailerLiteImportService
{
    public async Task<MailerLiteSyncSnapshot?> GetLastReconciliationAsync(CancellationToken ct = default)
    {
        var state = await repository.GetSyncStateAsync(MailerLiteSyncKeys.Reconciliation, ct);
        return state is null ? null : new MailerLiteSyncSnapshot(state.LastSyncAt, state.Summary);
    }

    public async Task<DriftReport> ComputeDriftAsync(CancellationToken ct = default)
    {
        var plan = await BuildPlanAsync(ct);

        int humansOutMlIn = 0;
        var activeUserIds = plan.Decisions
            .Where(d => IsVerifiedMatch(d.Outcome)
                && string.Equals(d.Status, "active", StringComparison.OrdinalIgnoreCase))
            .Select(d => d.TargetUserId)
            .OfType<Guid>()
            .Distinct();
        foreach (var userId in activeUserIds)
            if (await prefs.IsOptedOutAsync(userId, MessageCategory.Marketing, ct)) humansOutMlIn++;

        return new DriftReport(HumansOptedOutMlActive: humansOutMlIn, HumansOptedInMlAbsent: null);
    }

    // Only ever the Website group (the erroneous import pulled the whole account). Resolved by name, since ids
    // differ per environment. Read-only, so the "Humans - " write guard doesn't apply.
    private const string WebsiteGroupName = "Website";

    private const string SyncSource = "MailerLiteSync";

    private const string ResetSource = "MailerLiteSyncReset";

    // An opt-in with SubscribedAt before this predates the bad import and is kept. One-time GDPR remediation cutoff.
    private static readonly Instant BadImportCutoff = Instant.FromUtc(2026, 5, 19, 0, 1, 1);

    public async Task<ImportPlan> BuildPlanAsync(CancellationToken ct = default)
    {
        var websiteGroupId = await ResolveWebsiteGroupIdAsync(ct);

        var decisions = new List<SubscriberDecision>();
        var verified = new List<(int Index, MailerLiteSubscriber Sub, Guid UserId)>();
        var subs = new List<MailerLiteSubscriber>();
        await foreach (var s in ml.ListSubscribersAsync(ct))
            if (s.GroupIds.Contains(websiteGroupId, StringComparer.Ordinal))
                subs.Add(s);

        foreach (var s in subs)
        {
            // 1. Unconfirmed
            if (string.Equals(s.Status, "unconfirmed", StringComparison.OrdinalIgnoreCase))
            {
                decisions.Add(new SubscriberDecision(s.Email, s.Status,
                    SubscriberOutcome.UnconfirmedSkipped, null, null, null));
                continue;
            }

            // 2. Verified match. Count distinct owners so uniqueness drift surfaces as Ambiguous.
            var verifiedUserIds = (await userEmails.FindByAddressAsync(s.Email, aliased: true, verifiedOnly: true, ct))
                .Select(r => r.UserId).Distinct().ToList();
            if (verifiedUserIds.Count > 1)
            {
                decisions.Add(new SubscriberDecision(s.Email, s.Status,
                    SubscriberOutcome.AmbiguousEmailMatches, null, null, verifiedUserIds));
                continue;
            }
            if (verifiedUserIds.Count == 1)
            {
                var targetId = (await users.GetUserInfoAsync(verifiedUserIds[0], ct))?.Id ?? verifiedUserIds[0];
                // Outcome placeholder: classified below, once all of this human's addresses are known.
                verified.Add((decisions.Count, s, targetId));
                decisions.Add(new SubscriberDecision(s.Email, s.Status,
                    SubscriberOutcome.VerifiedPrefsAlreadyMatch, targetId, null, null));
                continue;
            }

            // 3. Deleting one of several unverified matches leaves another row
            // for provisioning to reuse, rather than creating a fresh verified contact.
            var rows = await userEmails.FindByAddressAsync(s.Email, aliased: true, verifiedOnly: false, ct);
            if (rows.Count > 1)
            {
                decisions.Add(new SubscriberDecision(s.Email, s.Status,
                    SubscriberOutcome.AmbiguousEmailMatches, null, null,
                    rows.Select(r => r.UserId).Distinct().ToList()));
                continue;
            }
            var row = rows.SingleOrDefault();
            if (row is not null)
            {
                decisions.Add(new SubscriberDecision(s.Email, s.Status,
                    SubscriberOutcome.ReplaceUnverifiedEmail, row.UserId, row.Id, null));
                continue;
            }

            // 4. No match
            decisions.Add(new SubscriberDecision(s.Email, s.Status,
                SubscriberOutcome.CreateNewHuman, null, null, null));
        }

        // One Marketing preference per human: every verified address of the same human
        // carries the outcome of that human's governing subscriber (MAILERLITE-3).
        foreach (var group in verified.GroupBy(v => v.UserId))
        {
            var governing = GoverningSubscriber(group.Select(v => v.Sub));
            var existing = await prefs.GetPreferenceOrNullAsync(group.Key, MessageCategory.Marketing, ct);
            var outcome = ClassifyVerifiedMatch(governing, existing);
            foreach (var v in group)
                decisions[v.Index] = decisions[v.Index] with { Outcome = outcome };
        }

        // GDPR remediation: revert Marketing opt-ins the erroneous import set on people outside the Website group.
        // They have no Website subscriber row, so the loop above never sees them.
        var websiteEmails = WebsiteSubscriberEmails(subs);
        var marketingPrefs = await prefs.GetPreferencesForCategoryAsync(MessageCategory.Marketing, ct);
        foreach (var u in await users.GetAllUserInfosAsync(ct))
            if (IsResetCandidate(u, marketingPrefs.GetValueOrDefault(u.Id), websiteEmails))
                decisions.Add(new SubscriberDecision(
                    u.Email ?? "(no verified email)", "n/a",
                    SubscriberOutcome.ResetMarketingFlag, u.Id, null, null));

        return new ImportPlan(decisions, subs.Count);
    }

    /// <summary>For the preview only: apply re-evaluates in <see cref="ApplyMarketingDeltaAsync"/>.</summary>
    private static SubscriberOutcome ClassifyVerifiedMatch(
        MailerLiteSubscriber ml, CommunicationPreferenceSnapshot? existingMarketing)
    {
        var mlOptedOut = !string.Equals(ml.Status, "active", StringComparison.OrdinalIgnoreCase);
        var mlActionAt = ml.UnsubscribedAt ?? ml.SubscribedAt;

        bool isBounceOrJunk = string.Equals(ml.Status, "bounced", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(ml.Status, "junk", StringComparison.OrdinalIgnoreCase);
        bool isUserAction = existingMarketing is not null
            && (existingMarketing.UpdateSource is "Profile" or "Guest" or "MagicLink" or "OneClick");
        bool humansNewerThanMl = existingMarketing is not null
            && mlActionAt is not null
            && existingMarketing.UpdatedAt > mlActionAt;

        if (!isBounceOrJunk && isUserAction && humansNewerThanMl)
            return SubscriberOutcome.VerifiedKeepHumansPref;

        if (existingMarketing is not null && existingMarketing.OptedOut == mlOptedOut)
            return SubscriberOutcome.VerifiedPrefsAlreadyMatch;

        // No row + ML opt-out: Marketing defaults to opted out, so already in sync.
        if (existingMarketing is null && mlOptedOut)
            return SubscriberOutcome.VerifiedPrefsAlreadyMatch;

        return mlOptedOut
            ? SubscriberOutcome.VerifiedFlipToOptOut
            : SubscriberOutcome.VerifiedFlipToOptIn;
    }

    public async Task<ImportResult> ApplyAsync(
        ImportPlan plan, int? maxPerOutcome = null, CancellationToken ct = default)
    {
        var actorUserId = await caller.RequireAdminAsync(ct);
        var start = clock.GetCurrentInstant();
        int created = 0, flippedIn = 0, flippedOut = 0, preserved = 0,
            replacedUnverified = 0, vanishedBetweenPlanAndApply = 0, marketingReset = 0, erasedSkipped = 0, errors = 0;
        var pulledIds = new HashSet<string>(StringComparer.Ordinal);

        var websiteGroupId = await ResolveWebsiteGroupIdAsync(ct);

        // Re-pull ML so plan and apply stay stateless. Website group only.
        var subsByEmail = new Dictionary<string, MailerLiteSubscriber>(StringComparer.OrdinalIgnoreCase);
        var websiteSubs = new List<MailerLiteSubscriber>();
        await foreach (var s in ml.ListSubscribersAsync(ct))
        {
            if (!s.GroupIds.Contains(websiteGroupId, StringComparer.Ordinal)) continue;
            subsByEmail[s.Email] = s;
            websiteSubs.Add(s);
            pulledIds.Add(s.Id);
        }
        var websiteEmails = WebsiteSubscriberEmails(websiteSubs);

        var (toProcess, throttled) = ApplyThrottle(plan.Decisions, maxPerOutcome);

        // From the whole plan, not just the throttled slice, so a held-back opt-out still governs (MAILERLITE-3).
        var verifiedEmailsByUser = plan.Decisions
            .Where(d => IsVerifiedMatch(d.Outcome) && d.TargetUserId is not null)
            .GroupBy(d => d.TargetUserId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(d => d.Email).ToList());
        var appliedUsers = new HashSet<Guid>();
        var provisioningByEmail = plan.Decisions
            .Where(d => d.Outcome is SubscriberOutcome.ReplaceUnverifiedEmail or SubscriberOutcome.CreateNewHuman)
            .GroupBy(d => d.Email.Trim(), NormalizingEmailComparer.Instance)
            .ToDictionary(g => g.Key, g => g.ToList(), NormalizingEmailComparer.Instance);
        var appliedAddresses = new HashSet<string>(NormalizingEmailComparer.Instance);

        foreach (var d in toProcess)
        {
            try
            {
                // Reset candidates aren't ML subscribers — handle before the subsByEmail guard.
                if (d.Outcome == SubscriberOutcome.ResetMarketingFlag)
                {
                    if (await TryResetMarketingFlagAsync(d.TargetUserId!.Value, websiteEmails, ct))
                        marketingReset++;
                    continue;
                }

                if (!subsByEmail.ContainsKey(d.Email))
                {
                    vanishedBetweenPlanAndApply++;
                    logger.LogWarning("Subscriber {Email} vanished between plan and apply", d.Email);
                    continue;
                }

                switch (d.Outcome)
                {
                    case SubscriberOutcome.UnconfirmedSkipped:
                    case SubscriberOutcome.AmbiguousEmailMatches:
                        break;

                    case SubscriberOutcome.VerifiedPrefsAlreadyMatch:
                    case SubscriberOutcome.VerifiedFlipToOptIn:
                    case SubscriberOutcome.VerifiedFlipToOptOut:
                    case SubscriberOutcome.VerifiedKeepHumansPref:
                        {
                            var userId = d.TargetUserId!.Value;
                            if (!appliedUsers.Add(userId)) break; // applied once per human, not per address
                            var governing = GoverningSubscriber(verifiedEmailsByUser[userId]
                                .Select(e => subsByEmail.GetValueOrDefault(e))
                                .OfType<MailerLiteSubscriber>());
                            var delta = await ApplyMarketingDeltaAsync(userId, governing, ct);
                            if (delta == DeltaResult.FlippedToOptIn) flippedIn++;
                            else if (delta == DeltaResult.FlippedToOptOut) flippedOut++;
                            else if (delta == DeltaResult.Preserved) preserved++;
                            break;
                        }

                    case SubscriberOutcome.ReplaceUnverifiedEmail:
                    case SubscriberOutcome.CreateNewHuman:
                        {
                            if (!appliedAddresses.Add(d.Email.Trim())) break;
                            var addressDecisions = provisioningByEmail[d.Email.Trim()];
                            // A throttled alias still carries consent evidence, just as for verified humans above.
                            var governing = GoverningSubscriber(addressDecisions
                                .Select(decision => subsByEmail.GetValueOrDefault(decision.Email))
                                .OfType<MailerLiteSubscriber>());
                            var provisioningDecision = addressDecisions.FirstOrDefault(
                                decision => decision.Outcome == SubscriberOutcome.ReplaceUnverifiedEmail) ?? d;
                            var replacing = provisioningDecision.Outcome == SubscriberOutcome.ReplaceUnverifiedEmail;
                            // A replacement provisions a separate contact, so target its returned id, not TargetUserId.
                            var (provUserId, provCreated) = replacing
                                ? await provisioning.ReplaceUnverifiedEmailAsync(
                                    provisioningDecision.TargetUserId!.Value, provisioningDecision.UnverifiedEmailIdToDelete!.Value,
                                    governing.Email, displayName: null, ContactSource.MailerLite, ct)
                                : await provisioning.FindOrCreateUserByEmailAsync(
                                    governing.Email, displayName: null, ContactSource.MailerLite, ct);
                            if (provUserId is not { } provisionedUserId)
                            {
                                erasedSkipped++;
                                break;
                            }

                            if (provCreated) created++;
                            var delta = await ApplyMarketingDeltaAsync(provisionedUserId, governing, ct);
                            if (delta == DeltaResult.FlippedToOptIn) flippedIn++;
                            else if (delta == DeltaResult.FlippedToOptOut) flippedOut++;
                            if (replacing) replacedUnverified++;
                            break;
                        }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                errors++;
                logger.LogError(ex, "MailerLite apply failed for {Email}", d.Email);
            }
        }

        var elapsed = clock.GetCurrentInstant() - start;
        var result = new ImportResult(
            TotalPulled: pulledIds.Count,
            HumansCreated: created,
            PrefsFlippedToOptIn: flippedIn,
            PrefsFlippedToOptOut: flippedOut,
            PrefsKeptByConflict: preserved,
            MarketingFlagsReset: marketingReset,
            UnverifiedEmailsReplaced: replacedUnverified,
            AmbiguousSkipped: plan.Counts.AmbiguousMultipleVerified,
            UnconfirmedSkipped: plan.Counts.UnconfirmedSkipped,
            ErasedSkipped: erasedSkipped,
            VanishedBetweenPlanAndApply: vanishedBetweenPlanAndApply,
            DecisionsThrottled: throttled,
            Errors: errors,
            Elapsed: elapsed);

        // The section's own state first, so the audit entry can point at a row that exists.
        var state = await repository.UpsertSyncStateAsync(new MailerLiteSyncState
        {
            Key = MailerLiteSyncKeys.Reconciliation,
            LastSyncAt = clock.GetCurrentInstant(),
            Summary = result.FormatSummary(),
        }, ct);

        await audit.LogAsync(
            MailerLiteAuditActions.MailerLiteReconciliationCompleted,
            subjectType: "MailerLite", subjectId: state.Id,
            description: result.FormatSummary(),
            actorUserId: actorUserId);

        return result;
    }

    /// <summary>Keeps input order. Null or non-positive processes everything.</summary>
    private static (IReadOnlyList<SubscriberDecision> ToProcess, int Throttled) ApplyThrottle(
        IReadOnlyList<SubscriberDecision> decisions, int? maxPerOutcome)
    {
        if (maxPerOutcome is not { } limit || limit <= 0)
            return (decisions, 0);

        var counts = new Dictionary<SubscriberOutcome, int>();
        var toProcess = new List<SubscriberDecision>(decisions.Count);
        int throttled = 0;
        foreach (var d in decisions)
        {
            // No-write outcomes bypass the throttle to avoid double-counting against plan.Counts.
            if (d.Outcome is SubscriberOutcome.UnconfirmedSkipped
                          or SubscriberOutcome.AmbiguousEmailMatches
                          or SubscriberOutcome.VerifiedPrefsAlreadyMatch)
            {
                toProcess.Add(d);
                continue;
            }

            counts.TryGetValue(d.Outcome, out var taken);
            if (taken < limit)
            {
                counts[d.Outcome] = taken + 1;
                toProcess.Add(d);
            }
            else
            {
                throttled++;
            }
        }
        return (toProcess, throttled);
    }

    private static bool IsVerifiedMatch(SubscriberOutcome outcome) => outcome
        is SubscriberOutcome.VerifiedPrefsAlreadyMatch
        or SubscriberOutcome.VerifiedFlipToOptIn
        or SubscriberOutcome.VerifiedFlipToOptOut
        or SubscriberOutcome.VerifiedKeepHumansPref;

    /// <summary>
    /// Decides a member's one Marketing preference when several of their addresses are in the Website group. Any
    /// opt-out beats active; bounce/junk beat unsubscribed (delivery facts skip the Humans-wins rule); then the latest
    /// ML action; then email and id, so the result never depends on enumeration order.
    /// </summary>
    private static MailerLiteSubscriber GoverningSubscriber(IEnumerable<MailerLiteSubscriber> subs) =>
        subs.OrderBy(s => string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(s => s.Status.Equals("bounced", StringComparison.OrdinalIgnoreCase)
                      || s.Status.Equals("junk", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(s => s.UnsubscribedAt ?? s.SubscribedAt)
            .ThenBy(s => s.Email, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .First();

    private enum DeltaResult { NoChange, FlippedToOptIn, FlippedToOptOut, Preserved }

    private async Task<DeltaResult> ApplyMarketingDeltaAsync(
        Guid userId, MailerLiteSubscriber subscriber, CancellationToken ct)
    {
        var mlOptedOut = !string.Equals(subscriber.Status, "active", StringComparison.OrdinalIgnoreCase);
        var marketing = await prefs.GetPreferenceOrNullAsync(userId, MessageCategory.Marketing, ct);

        var outcome = ClassifyVerifiedMatch(subscriber, marketing);
        switch (outcome)
        {
            case SubscriberOutcome.VerifiedKeepHumansPref:
                return DeltaResult.Preserved;
            case SubscriberOutcome.VerifiedPrefsAlreadyMatch:
                return DeltaResult.NoChange;
        }

        await prefWrite.UpdatePreferenceAsync(userId, MessageCategory.Marketing,
            optedOut: mlOptedOut, source: SyncSource, ct);
        return mlOptedOut ? DeltaResult.FlippedToOptOut : DeltaResult.FlippedToOptIn;
    }

    private async Task<string> ResolveWebsiteGroupIdAsync(CancellationToken ct)
    {
        var groups = await ml.ListGroupsAsync(ct);
        var website = groups.FirstOrDefault(g =>
            string.Equals(g.Name, WebsiteGroupName, StringComparison.OrdinalIgnoreCase));
        return website?.Id
            ?? throw new InvalidOperationException(
                $"MailerLite group '{WebsiteGroupName}' not found — refusing to import or reset " +
                "(would otherwise sweep the whole account / reset every opted-in human).");
    }

    private static HashSet<string> WebsiteSubscriberEmails(IEnumerable<MailerLiteSubscriber> websiteSubs) =>
        websiteSubs
            .Select(s => s.Email)
            .ToHashSet(NormalizingEmailComparer.Instance);

    /// <summary>
    /// Opted in by the erroneous import, no consent before <see cref="BadImportCutoff"/>, and in the Website group
    /// under none of their addresses. Website members belong to the import loop (active means opt-in, unsubscribed
    /// stays opt-out); non-members are collateral, so the row is deleted (back to null).
    /// </summary>
    private static bool IsResetCandidate(
        UserInfo user, CommunicationPreferenceSnapshot? marketing, HashSet<string> websiteEmails)
    {
        if (marketing is null || marketing.OptedOut) return false;
        if (!string.Equals(marketing.UpdateSource, SyncSource, StringComparison.Ordinal)) return false;
        if (marketing.SubscribedAt is { } subscribedAt && subscribedAt < BadImportCutoff) return false;
        return !user.UserEmails.Any(e => websiteEmails.Contains(e.Email));
    }

    // Re-checks against current state so a preference the member set between preview and commit isn't clobbered.
    private async Task<bool> TryResetMarketingFlagAsync(
        Guid userId, HashSet<string> websiteEmails, CancellationToken ct)
    {
        var info = await users.GetUserInfoAsync(userId, ct);
        if (info is null
            || !IsResetCandidate(info, await prefs.GetPreferenceOrNullAsync(userId, MessageCategory.Marketing, ct), websiteEmails))
            return false;
        await prefWrite.ResetPreferenceAsync(userId, MessageCategory.Marketing, ResetSource, ct);
        return true;
    }
}
