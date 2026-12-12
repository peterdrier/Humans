using Humans.Audit.Contracts;
using Humans.Base.Helpers;
using Humans.Users.Contracts;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Dtos;
using NodaTime;
using Humans.Tickets.Data;
using Humans.Tickets.Domain;

namespace Humans.Tickets.Services;

internal sealed class AttendeeContactImportService(
    ITicketRepository ticketRepository,
    IUserEmailService userEmails,
    IAccountProvisioningService provisioning,
    IUserService users,
    IEventParticipationManagement participations,
    ISettingsService settingsService,
    IAuditLogService audit,
    IClock clock,
    TicketsCaller ticketsCaller,
    ILogger<AttendeeContactImportService> logger) : IAttendeeContactImportService
{
    public async Task<AttendeeImportPlan> BuildPlanAsync(CancellationToken ct = default)
    {
        var eventId = await RequireActiveVendorEventIdAsync(ct);

        var unmatched = await ticketRepository.GetUnmatchedActiveAttendeesAsync(eventId, ct);
        var decisions = new List<AttendeeImportDecision>();

        foreach (var a in unmatched.Where(a => string.IsNullOrWhiteSpace(a.AttendeeEmail)))
        {
            decisions.Add(await ClassifyAsync(a, [], [], ct));
        }

        // Group by normalized email so one buyer = one decision.
        var grouped = unmatched
            .Where(a => !string.IsNullOrWhiteSpace(a.AttendeeEmail))
            .GroupBy(a => a.AttendeeEmail!.Trim(), NormalizingEmailComparer.Instance);

        foreach (var group in grouped)
        {
            // Stable lead across GET/POST — repo has no ORDER BY.
            var members = group.OrderBy(m => m.VendorTicketId, StringComparer.Ordinal).ToList();
            var lead = members[0];
            var additional = members.Skip(1).Select(m => m.Id).ToList();
            var observed = members
                .Select(ResolveDisplayName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            decisions.Add(await ClassifyAsync(lead, additional, observed, ct));
        }

        return new AttendeeImportPlan(decisions, unmatched.Count);
    }

    public async Task<AttendeeImportResult> ApplyAsync(
        AttendeeImportPlan plan,
        IReadOnlySet<Guid> selectedAttendeeIds,
        CancellationToken ct = default)
    {
        var actorUserId = await ticketsCaller.RequireTicketsAdminAsync(ct);
        var start = clock.GetCurrentInstant();

        var eventId = await RequireActiveVendorEventIdAsync(ct);

        // Re-query so plan/apply are stateless (a sync between plan and apply is tolerated).
        var freshById = await LoadFreshUnmatchedAttendeesByIdAsync(eventId, ct);
        ct.ThrowIfCancellationRequested();
        // Provisioning commits in Users before attendee links and participation save here.
        // Once writes begin, closing the tab must not strand that work or its batch audit.
        ct = CancellationToken.None;
        var importState = new AttendeeImportApplyState();

        foreach (var d in plan.Decisions.Where(d => selectedAttendeeIds.Contains(d.AttendeeId)))
        {
            importState.Attempted++;

            var resolved = ResolveFreshAttendeeGroup(d, freshById);

            if (resolved.Count == 0)
            {
                importState.Vanished++;
                continue;
            }

            try
            {
                await ApplyResolvedImportDecisionAsync(d, resolved, importState, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                importState.Errors++;
                logger.LogError(ex,
                    "Attendee contact import failed for {AttendeeId} ({Email})",
                    d.AttendeeId, d.Email);
            }
        }

        if (importState.ToUpsert.Count > 0)
        {
            await ticketRepository.UpsertAttendeesAsync(importState.ToUpsert, ct);
        }

        var active = settingsService.GetActiveEventSettings();
        if (active is not null)
        {
            foreach (var group in importState.ToUpsert.GroupBy(a => a.MatchedUserId!.Value))
            {
                var earliestScan = group.Min(a => a.CheckedInAt);
                await participations.RecordParticipationAsync(
                    group.Key, active.Id,
                    earliestScan is not null ? ParticipationStatus.Attended : ParticipationStatus.Ticketed,
                    earliestScan, ct);
            }
        }

        var result = new AttendeeImportResult(
            TotalAttempted: importState.Attempted,
            UsersCreated: importState.Created,
            AttachedToExistingVerified: importState.Attached,
            UnverifiedRowsDeletedAndUserCreated: importState.Replaced,
            AmbiguousSkipped: importState.Ambiguous,
            NoEmailSkipped: importState.NoEmail,
            ErasedSkipped: importState.Erased,
            VanishedBetweenPlanAndApply: importState.Vanished,
            Errors: importState.Errors,
            Elapsed: clock.GetCurrentInstant() - start);

        await audit.LogAsync(
            TicketsAuditActions.TicketContactsImported,
            "Tickets", Guid.Empty,
            description: result.FormatSummary(),
            actorUserId: actorUserId);

        return result;
    }

    private async Task<string> RequireActiveVendorEventIdAsync(CancellationToken ct)
    {
        var state = await ticketRepository.GetSyncStateAsync(ct);
        return string.IsNullOrEmpty(state?.VendorEventId)
            ? throw new InvalidOperationException("No active vendor event id — sync has not run.")
            : state.VendorEventId;
    }

    private async Task<Dictionary<Guid, TicketAttendee>> LoadFreshUnmatchedAttendeesByIdAsync(
        string eventId,
        CancellationToken ct)
    {
        var freshUnmatched = await ticketRepository.GetUnmatchedActiveAttendeesAsync(eventId, ct);
        return freshUnmatched.ToDictionary(a => a.Id);
    }

    private List<TicketAttendee> ResolveFreshAttendeeGroup(
        AttendeeImportDecision decision,
        IReadOnlyDictionary<Guid, TicketAttendee> freshById)
    {
        var groupIds = new List<Guid>(1 + (decision.AdditionalAttendeeIds?.Count ?? 0))
            { decision.AttendeeId };
        if (decision.AdditionalAttendeeIds is { Count: > 0 } more)
            groupIds.AddRange(more);

        var resolved = new List<TicketAttendee>();
        foreach (var groupId in groupIds)
        {
            if (!freshById.TryGetValue(groupId, out var attendee))
            {
                logger.LogWarning(
                    "Attendee {AttendeeId} ({Email}) vanished between plan and apply",
                    groupId, decision.Email);
                continue;
            }

            if (!NormalizingEmailComparer.Instance.Equals(
                    attendee.AttendeeEmail?.Trim(),
                    decision.Email?.Trim()))
            {
                logger.LogWarning(
                    "Attendee {AttendeeId} email drifted between plan ({PlanEmail}) and apply ({FreshEmail}); skipping",
                    groupId, decision.Email, attendee.AttendeeEmail);
                continue;
            }

            resolved.Add(attendee);
        }

        return resolved;
    }

    private async Task ApplyResolvedImportDecisionAsync(
        AttendeeImportDecision decision,
        IReadOnlyList<TicketAttendee> resolved,
        AttendeeImportApplyState state,
        CancellationToken ct)
    {
        switch (decision.Outcome)
        {
            case AttendeeImportOutcome.SkipNoEmail:
                state.NoEmail++;
                return;

            case AttendeeImportOutcome.SkipVoided:
                return;

            case AttendeeImportOutcome.AmbiguousEmailMatches:
                state.Ambiguous++;
                logger.LogWarning(
                    "Attendee {AttendeeId} email {Email} has ambiguous matching rows owned by {UserIds}",
                    decision.AttendeeId, decision.Email, decision.AmbiguousUserIds);
                return;

            case AttendeeImportOutcome.AttachVerified:
                AttachResolvedAttendees(resolved, decision.TargetUserId!.Value, state);
                state.Attached++;
                return;

            case AttendeeImportOutcome.DeleteUnverifiedThenCreate:
            case AttendeeImportOutcome.CreateNewUser:
                var replacing = decision.Outcome == AttendeeImportOutcome.DeleteUnverifiedThenCreate;
                var provisioned = replacing
                    ? await provisioning.ReplaceUnverifiedEmailAsync(
                        decision.UnverifiedRowUserId!.Value, decision.UnverifiedEmailIdToDelete!.Value,
                        decision.Email!, decision.AttendeeName, ContactSource.TicketTailor, ct)
                    : await provisioning.FindOrCreateUserByEmailAsync(
                        decision.Email!, decision.AttendeeName, ContactSource.TicketTailor, ct);
                if (provisioned.UserId is not { } userId)
                {
                    state.Erased++;
                    return;
                }

                AttachResolvedAttendees(resolved, userId, state);
                if (provisioned.Created) state.Created++;
                if (replacing) state.Replaced++;
                return;
        }
    }

    private static void AttachResolvedAttendees(
        IEnumerable<TicketAttendee> resolved,
        Guid userId,
        AttendeeImportApplyState state)
    {
        foreach (var attendee in resolved)
        {
            attendee.MatchedUserId = userId;
            state.ToUpsert.Add(attendee);
        }
    }

    private async Task<AttendeeImportDecision> ClassifyAsync(
        TicketAttendee a,
        IReadOnlyList<Guid> additionalAttendeeIds,
        IReadOnlyList<string> observedNames,
        CancellationToken ct)
    {
        var name = ResolveDisplayName(a);
        var addl = additionalAttendeeIds.Count > 0 ? additionalAttendeeIds : null;
        var names = observedNames.Count > 0 ? observedNames : null;

        if (string.IsNullOrWhiteSpace(a.AttendeeEmail))
        {
            return new AttendeeImportDecision(
                a.Id, a.AttendeeEmail, name, a.VendorTicketId,
                AttendeeImportOutcome.SkipNoEmail,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: addl,
                ObservedNames: names);
        }

        var verifiedUserIds = (await userEmails.FindByAddressAsync(a.AttendeeEmail, aliased: true, verifiedOnly: true, ct))
            .Select(r => r.UserId).Distinct().ToList();

        if (verifiedUserIds.Count > 1)
        {
            return new AttendeeImportDecision(
                a.Id, a.AttendeeEmail, name, a.VendorTicketId,
                AttendeeImportOutcome.AmbiguousEmailMatches,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: verifiedUserIds,
                AdditionalAttendeeIds: addl,
                ObservedNames: names);
        }

        if (verifiedUserIds.Count == 1)
        {
            var liveTarget = (await users.GetUserInfoAsync(verifiedUserIds[0], ct))?.Id ?? verifiedUserIds[0];
            return new AttendeeImportDecision(
                a.Id, a.AttendeeEmail, name, a.VendorTicketId,
                AttendeeImportOutcome.AttachVerified,
                TargetUserId: liveTarget,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: addl,
                ObservedNames: names);
        }

        var existingRows = await userEmails.FindByAddressAsync(a.AttendeeEmail, aliased: true, verifiedOnly: false, ct);
        if (existingRows.Count > 1)
        {
            // Deleting one row would leave another for provisioning to select,
            // attaching the ticket to an unverified account instead of creating one.
            return new AttendeeImportDecision(
                a.Id, a.AttendeeEmail, name, a.VendorTicketId,
                AttendeeImportOutcome.AmbiguousEmailMatches,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: existingRows.Select(r => r.UserId).Distinct().ToList(),
                AdditionalAttendeeIds: addl,
                ObservedNames: names);
        }

        var existingRow = existingRows.FirstOrDefault();
        if (existingRow is not null)
        {
            return new AttendeeImportDecision(
                a.Id, a.AttendeeEmail, name, a.VendorTicketId,
                AttendeeImportOutcome.DeleteUnverifiedThenCreate,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: existingRow.Id,
                UnverifiedRowUserId: existingRow.UserId,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: addl,
                ObservedNames: names);
        }

        return new AttendeeImportDecision(
            a.Id, a.AttendeeEmail, name, a.VendorTicketId,
            AttendeeImportOutcome.CreateNewUser,
            TargetUserId: null,
            UnverifiedEmailIdToDelete: null,
            UnverifiedRowUserId: null,
            AmbiguousUserIds: null,
            AdditionalAttendeeIds: addl,
            ObservedNames: names);
    }

    private static string? ResolveDisplayName(TicketAttendee a) =>
        string.IsNullOrWhiteSpace(a.AttendeeName) ? null : a.AttendeeName.Trim();

    private sealed class AttendeeImportApplyState
    {
        public List<TicketAttendee> ToUpsert { get; } = [];
        public int Attempted { get; set; }
        public int Created { get; set; }
        public int Attached { get; set; }
        public int Replaced { get; set; }
        public int Ambiguous { get; set; }
        public int NoEmail { get; set; }
        public int Erased { get; set; }
        public int Vanished { get; set; }
        public int Errors { get; set; }
    }
}
