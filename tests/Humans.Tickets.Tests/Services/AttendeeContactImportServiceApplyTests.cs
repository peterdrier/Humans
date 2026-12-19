using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Users.Contracts;
using Humans.Tickets.Data;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Dtos;
using Humans.Tickets.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Humans.Tickets.Domain;

namespace Humans.Tickets.Tests.Services;

public class AttendeeContactImportServiceApplyTests
{
    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Apply_AttachVerified_SetsMatchedUserId(bool scanned)
    {
        var harness = new ApplyHarness();
        var scan = Instant.FromUtc(2026, 5, 12, 10, 0);
        var attendeeId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var attendee = new TicketAttendee
        {
            Id = attendeeId,
            VendorTicketId = "tkt_v",
            VendorEventId = "evt_active",
            AttendeeEmail = "jane@x.com",
            Status = TicketAttendeeStatus.Valid,
            MatchedUserId = null,
        };
        attendee.CheckedInAt = scanned ? scan : null;
        harness.WithUnmatched(attendee);
        harness.WithActiveYear(2026);

        var plan = new AttendeeImportPlan([
                new AttendeeImportDecision(
                    attendeeId, "jane@x.com", "Jane Doe", "tkt_v",
                    AttendeeImportOutcome.AttachVerified,
                    TargetUserId: targetUserId,
                    UnverifiedEmailIdToDelete: null,
                    UnverifiedRowUserId: null,
                    AmbiguousUserIds: null),
            ],
            TotalUnmatched: 1);

        var actorId = Guid.NewGuid();
        var result = await harness.Service.As(harness.Caller, actorId).ApplyAsync(plan, new HashSet<Guid> { attendeeId });

        result.AttachedToExistingVerified.Should().Be(1);
        result.UsersCreated.Should().Be(0);
        attendee.MatchedUserId.Should().Be(targetUserId);

        await harness.TicketRepo.Received(1)
            .UpsertAttendeesAsync(Arg.Is<IReadOnlyList<TicketAttendee>>(
                l => l.Count == 1 && l[0].Id == attendeeId), Arg.Any<CancellationToken>());

        harness.UsersWrite.ReceivedCalls().Should().BeEmpty();

        await harness.Audit.Received(1).LogAsync(
            TicketsAuditActions.TicketContactsImported,
            "Tickets", Guid.Empty,
            Arg.Is<string>(s => s.Contains("attached=1")),
            actorId);
    }

    [HumansTheory]
    [Xunit.InlineData("none")]
    [Xunit.InlineData("provisioning")]
    [Xunit.InlineData("attendee-save")]
    public async Task Apply_CreateUserCancelledRequest_StillCompletes(string cancelAt)
    {
        var harness = new ApplyHarness();
        using var request = new CancellationTokenSource();
        var attendeeId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        var attendee = new TicketAttendee
        {
            Id = attendeeId,
            VendorTicketId = "tkt_v",
            VendorEventId = "evt_active",
            AttendeeEmail = "fresh@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        harness.WithUnmatched(attendee);
        harness.WithActiveYear(2026);
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                "fresh@x.com", "Fresh Face", ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                if (string.Equals(cancelAt, "provisioning", StringComparison.Ordinal)) await request.CancelAsync();
                return new AccountProvisioningResult(newUserId, Created: true);
            });
        harness.TicketRepo.UpsertAttendeesAsync(Arg.Any<IReadOnlyList<TicketAttendee>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                if (string.Equals(cancelAt, "attendee-save", StringComparison.Ordinal)) await request.CancelAsync();
            });
        harness.UsersWrite.RecordParticipationAsync(
                newUserId, ApplyHarness.ActiveEventId, ParticipationStatus.Ticketed, null, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });

        var plan = new AttendeeImportPlan([
                new AttendeeImportDecision(
                    attendeeId, "fresh@x.com", "Fresh Face", "tkt_v",
                    AttendeeImportOutcome.CreateNewUser,
                    null, null, null, null),
            ],
            1);

        var actorId = Guid.NewGuid();
        var importToken = string.Equals(cancelAt, "none", StringComparison.Ordinal) ? CancellationToken.None : request.Token;
        var result = await harness.Service.As(harness.Caller, actorId).ApplyAsync(plan, new HashSet<Guid> { attendeeId }, importToken);

        await harness.TicketRepo.Received(1).GetUnmatchedActiveAttendeesAsync("evt_active", importToken);
        await harness.TicketRepo.Received(1).UpsertAttendeesAsync(
            Arg.Is<IReadOnlyList<TicketAttendee>>(rows => rows.Count == 1 && rows[0].MatchedUserId == newUserId),
            CancellationToken.None);
        await harness.Audit.Received(1).LogAsync(
            TicketsAuditActions.TicketContactsImported, "Tickets", Guid.Empty,
            Arg.Is<string>(summary => summary.Contains("created=1")), actorId);
        result.UsersCreated.Should().Be(1);
        attendee.MatchedUserId.Should().Be(newUserId);

        await harness.Provisioning.Received(1).FindOrCreateUserByEmailAsync(
            "fresh@x.com", "Fresh Face", ContactSource.TicketTailor, CancellationToken.None);

        harness.UsersWrite.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Apply_DeleteUnverifiedThenCreate_UsesAtomicOwnerReplacement()
    {
        var harness = new ApplyHarness();
        var attendeeId = Guid.NewGuid();
        var squatterId = Guid.NewGuid();
        var squatterEmailId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        var attendee = new TicketAttendee
        {
            Id = attendeeId,
            VendorTicketId = "tkt_v",
            VendorEventId = "evt_active",
            AttendeeEmail = "victim@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        harness.WithUnmatched(attendee);
        harness.WithActiveYear(2026);
        harness.Provisioning.ReplaceUnverifiedEmailAsync(
                squatterId, squatterEmailId, "victim@x.com", "Victim", ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(newUserId, true));

        var plan = new AttendeeImportPlan([
                new AttendeeImportDecision(
                    attendeeId, "victim@x.com", "Victim", "tkt_v",
                    AttendeeImportOutcome.DeleteUnverifiedThenCreate,
                    TargetUserId: null,
                    UnverifiedEmailIdToDelete: squatterEmailId,
                    UnverifiedRowUserId: squatterId,
                    AmbiguousUserIds: null),
            ],
            1);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { attendeeId });

        result.UnverifiedRowsDeletedAndUserCreated.Should().Be(1);
        result.UsersCreated.Should().Be(1);
        attendee.MatchedUserId.Should().Be(newUserId);

        await harness.Provisioning.Received(1).ReplaceUnverifiedEmailAsync(
            squatterId, squatterEmailId, "victim@x.com", "Victim", ContactSource.TicketTailor, Arg.Any<CancellationToken>());
        await harness.UserEmails.DidNotReceiveWithAnyArgs().DeletePlainEmailAsync(default, default);
    }

    [HumansFact]
    public async Task Apply_OnlyProcessesSelectedAttendees()
    {
        var harness = new ApplyHarness();
        var pickedId = Guid.NewGuid();
        var skippedId = Guid.NewGuid();
        var picked = new TicketAttendee
        {
            Id = pickedId,
            VendorTicketId = "tkt_p",
            VendorEventId = "evt_active",
            AttendeeEmail = "p@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        var unselected = new TicketAttendee
        {
            Id = skippedId,
            VendorTicketId = "tkt_s",
            VendorEventId = "evt_active",
            AttendeeEmail = "s@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        harness.WithUnmatched(picked);
        harness.WithUnmatched(unselected);
        harness.WithActiveYear(2026);
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                Arg.Any<string>(), Arg.Any<string?>(), ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(_ => new AccountProvisioningResult(Guid.NewGuid(), true));

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(pickedId, "p@x.com", "P", "tkt_p",
                    AttendeeImportOutcome.CreateNewUser, null, null, null, null),
                new AttendeeImportDecision(skippedId, "s@x.com", "S", "tkt_s",
                    AttendeeImportOutcome.CreateNewUser, null, null, null, null),
        ], 2);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { pickedId });

        result.TotalAttempted.Should().Be(1);
        result.UsersCreated.Should().Be(1);
        picked.MatchedUserId.Should().NotBeNull();
        unselected.MatchedUserId.Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData("buyer@x.com", "buyer@x.com")]
    [Xunit.InlineData("buyer@gmail.com", "BUYER@googlemail.com")]
    [Xunit.InlineData("buyer@googlemail.com", "buyer@gmail.com")]
    public async Task Apply_GroupedDecision_MatchesWholeGroup(string email, string alternate)
    {
        var harness = new ApplyHarness();
        var leadId = Guid.NewGuid();
        var extraId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        var lead = new TicketAttendee
        {
            Id = leadId,
            VendorTicketId = "tkt_1",
            VendorEventId = "evt_active",
            AttendeeEmail = email,
            Status = TicketAttendeeStatus.Valid,
        };
        var extra = new TicketAttendee
        {
            Id = extraId,
            VendorTicketId = "tkt_2",
            VendorEventId = "evt_active",
            AttendeeEmail = alternate,
            Status = TicketAttendeeStatus.Valid,
        };
        harness.WithUnmatched(lead);
        harness.WithUnmatched(extra);
        harness.WithActiveYear(2026);
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                email, "Sara Smith", ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(newUserId, true));

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(
                leadId, email, "Sara Smith", "tkt_1",
                AttendeeImportOutcome.CreateNewUser,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: [extraId],
                ObservedNames: ["Sara Smith"]),
        ], 2);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { leadId });

        result.TotalAttempted.Should().Be(1);
        result.UsersCreated.Should().Be(1);
        lead.MatchedUserId.Should().Be(newUserId);
        extra.MatchedUserId.Should().Be(newUserId);

        // Provisioning runs once even though two attendees share the email.
        await harness.Provisioning.Received(1).FindOrCreateUserByEmailAsync(
            email, "Sara Smith", ContactSource.TicketTailor, Arg.Any<CancellationToken>());

        // Upsert receives both rows so DB is updated for every grouped attendee.
        await harness.TicketRepo.Received(1)
            .UpsertAttendeesAsync(Arg.Is<IReadOnlyList<TicketAttendee>>(
                l => l.Count == 2
                    && l.Any(x => x.Id == leadId)
                    && l.Any(x => x.Id == extraId)),
                Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Apply_GroupedAttachVerified_ReachesWholeGroup(bool scanned)
    {
        var harness = new ApplyHarness();
        var scan = Instant.FromUtc(2026, 5, 12, 10, 0);
        var leadId = Guid.NewGuid();
        var extraId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var lead = new TicketAttendee
        {
            Id = leadId,
            VendorTicketId = "tkt_1",
            VendorEventId = "evt_active",
            AttendeeEmail = "buyer@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        var extra = new TicketAttendee
        {
            Id = extraId,
            VendorTicketId = "tkt_2",
            VendorEventId = "evt_active",
            AttendeeEmail = "buyer@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        lead.CheckedInAt = scanned ? scan : null;
        extra.CheckedInAt = scanned ? scan - Duration.FromHours(1) : null;
        harness.WithUnmatched(lead);
        harness.WithUnmatched(extra);
        harness.WithActiveYear(2026);

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(
                leadId, "buyer@x.com", "Sara Smith", "tkt_1",
                AttendeeImportOutcome.AttachVerified,
                TargetUserId: targetUserId,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: [extraId]),
        ], 2);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { leadId });

        result.AttachedToExistingVerified.Should().Be(1);
        lead.MatchedUserId.Should().Be(targetUserId);
        extra.MatchedUserId.Should().Be(targetUserId);

        // Historical scans are retained, never attributed to the active event.
        harness.UsersWrite.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Apply_GroupMemberEmailDrifted_IsSkipped()
    {
        var harness = new ApplyHarness();
        var leadId = Guid.NewGuid();
        var driftedId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        var lead = new TicketAttendee
        {
            Id = leadId,
            VendorTicketId = "tkt_1",
            VendorEventId = "evt_active",
            AttendeeEmail = "buyer@x.com",
            Status = TicketAttendeeStatus.Valid,
        };
        var drifted = new TicketAttendee
        {
            Id = driftedId,
            VendorTicketId = "tkt_2",
            VendorEventId = "evt_active",
            AttendeeEmail = "different@x.com", // email changed since plan
            Status = TicketAttendeeStatus.Valid,
        };
        harness.WithUnmatched(lead);
        harness.WithUnmatched(drifted);
        harness.WithActiveYear(2026);
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                "buyer@x.com", Arg.Any<string?>(), ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(newUserId, true));

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(
                leadId, "buyer@x.com", "Sara Smith", "tkt_1",
                AttendeeImportOutcome.CreateNewUser,
                TargetUserId: null,
                UnverifiedEmailIdToDelete: null,
                UnverifiedRowUserId: null,
                AmbiguousUserIds: null,
                AdditionalAttendeeIds: [driftedId]),
        ], 2);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { leadId });

        // Lead still wins; drifted is silently skipped (logged), not vanished.
        result.UsersCreated.Should().Be(1);
        lead.MatchedUserId.Should().Be(newUserId);
        drifted.MatchedUserId.Should().BeNull();
        result.VanishedBetweenPlanAndApply.Should().Be(0);
    }

    [HumansFact]
    public async Task Apply_NoHistoricalEvent_SkipsStaleSelectionWithoutProvisioning()
    {
        var harness = new ApplyHarness();
        var attendeeId = Guid.NewGuid();
        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(attendeeId, "old@example.invalid", "Old", "old-ticket",
                AttendeeImportOutcome.CreateNewUser, null, null, null, null),
        ], 1);
        harness.TicketRepo.GetSyncStateAsync(Arg.Any<CancellationToken>()).Returns((TicketSyncState?)null);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid())
            .ApplyAsync(plan, new HashSet<Guid> { attendeeId });

        result.VanishedBetweenPlanAndApply.Should().Be(1);
        result.UsersCreated.Should().Be(0);
        await harness.TicketRepo.DidNotReceiveWithAnyArgs().GetUnmatchedActiveAttendeesAsync(default!);
        await harness.TicketRepo.DidNotReceiveWithAnyArgs().UpsertAttendeesAsync(default!);
        await harness.Provisioning.DidNotReceive().FindOrCreateUserByEmailAsync(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ContactSource>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Apply_AttendeeVanished_IsSkipped()
    {
        var harness = new ApplyHarness();
        var goneId = Guid.NewGuid();
        // No call to harness.WithUnmatched — the re-query returns empty.
        harness.WithActiveYear(2026);

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(goneId, "g@x.com", "G", "tkt_g",
                    AttendeeImportOutcome.CreateNewUser, null, null, null, null),
        ], 1);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { goneId });

        result.VanishedBetweenPlanAndApply.Should().Be(1);
        result.UsersCreated.Should().Be(0);

        await harness.Provisioning.DidNotReceive().FindOrCreateUserByEmailAsync(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ContactSource>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Apply_PerAttendeeFailure_DoesNotAbortBatch()
    {
        var harness = new ApplyHarness();
        var failId = Guid.NewGuid();
        var okId = Guid.NewGuid();
        harness.WithUnmatched(new TicketAttendee
        {
            Id = failId,
            VendorTicketId = "tkt_f",
            VendorEventId = "evt_active",
            AttendeeEmail = "f@x.com",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.WithUnmatched(new TicketAttendee
        {
            Id = okId,
            VendorTicketId = "tkt_o",
            VendorEventId = "evt_active",
            AttendeeEmail = "o@x.com",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.WithActiveYear(2026);
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                "f@x.com", Arg.Any<string?>(), ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        harness.Provisioning.FindOrCreateUserByEmailAsync(
                "o@x.com", Arg.Any<string?>(), ContactSource.TicketTailor, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(Guid.NewGuid(), true));

        var plan = new AttendeeImportPlan([
            new AttendeeImportDecision(failId, "f@x.com", "F", "tkt_f",
                    AttendeeImportOutcome.CreateNewUser, null, null, null, null),
                new AttendeeImportDecision(okId, "o@x.com", "O", "tkt_o",
                    AttendeeImportOutcome.CreateNewUser, null, null, null, null),
        ], 2);

        var result = await harness.Service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { failId, okId });

        result.Errors.Should().Be(1);
        result.UsersCreated.Should().Be(1);
    }
}

internal sealed class ApplyHarness
{
    public ITicketRepository TicketRepo { get; } = Substitute.For<ITicketRepository>();
    public IUserEmailService UserEmails { get; } = Substitute.For<IUserEmailService>();
    public IAccountProvisioningService Provisioning { get; } = Substitute.For<IAccountProvisioningService>();
    public IUserService Users { get; } = Substitute.For<IUserService>();
    public IEventParticipationManagement UsersWrite { get; } = Substitute.For<IEventParticipationManagement>();
    public ISettingsService Shifts { get; } = Substitute.For<ISettingsService>();
    public IAuditLogService Audit { get; } = Substitute.For<IAuditLogService>();
    public FakeClock Clock { get; } = new(Instant.FromUtc(2026, 5, 13, 12, 0));

    private readonly List<TicketAttendee> _unmatched = [];

    public ApplyHarness()
    {
        TicketRepo.GetSyncStateAsync(Arg.Any<CancellationToken>())
            .Returns(new TicketSyncState { Id = 1, VendorEventId = "evt_active" });
        TicketRepo.GetUnmatchedActiveAttendeesAsync(
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => _unmatched);
    }

    public void WithUnmatched(TicketAttendee a) => _unmatched.Add(a);

    /// <summary>The active event's id, whatever its year.</summary>
    public static readonly Guid ActiveEventId = Guid.NewGuid();

    public void WithActiveYear(int year)
    {
        Shifts.GetActiveEventSettings().Returns(BurnFixtures.Burn(id: ActiveEventId, year: year));
    }

    public AttendeeContactImportService Service => new(
        TicketRepo, UserEmails, Provisioning, Users, Audit, Clock,
        TestTicketsCaller.Create(Caller), NullLogger<AttendeeContactImportService>.Instance);

    public FakeCurrentUserContext Caller { get; } = new();
}
