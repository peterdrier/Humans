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
using Humans.Tickets.Domain;

namespace Humans.Tickets.Tests.Services;

public class AttendeeContactImportServicePlanTests
{
    [HumansTheory]
    [Xunit.InlineData(null)]
    [Xunit.InlineData("")]
    [Xunit.InlineData("  ")]
    public async Task Plan_NoHistoricalEvent_ReturnsAnEmptyPreview(string? vendorEventId)
    {
        var harness = new PlanHarness();
        TicketSyncState? state = vendorEventId is null ? null : new TicketSyncState { Id = 1, VendorEventId = vendorEventId };
        harness.TicketRepo.GetSyncStateAsync(Arg.Any<CancellationToken>()).Returns(state);

        var plan = await harness.Service.BuildPlanAsync();

        plan.Decisions.Should().BeEmpty();
        plan.TotalUnmatched.Should().Be(0);
        await harness.TicketRepo.DidNotReceiveWithAnyArgs().GetUnmatchedActiveAttendeesAsync(default!);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Plan_MultipleUnverifiedRows_SkipsWithoutDeletingOrProvisioning(bool sameOwner)
    {
        var harness = new PlanHarness();
        var attendee = new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_ambiguous",
            VendorEventId = "evt_active",
            AttendeeEmail = "victim@gmail.com",
            Status = TicketAttendeeStatus.Valid,
        };
        harness.AddUnmatched(attendee);
        var firstOwner = Guid.NewGuid();
        var secondOwner = sameOwner ? firstOwner : Guid.NewGuid();
        harness.UserEmails.FindByAddressAsync(attendee.AttendeeEmail, true, false, Arg.Any<CancellationToken>())
            .Returns([
                UserEmailFixtures.Row(firstOwner, "victim@gmail.com", verified: false),
                UserEmailFixtures.Row(secondOwner, "victim@googlemail.com", verified: false),
            ]);
        var service = harness.Service;
        var plan = await service.BuildPlanAsync();

        var decision = plan.Decisions.Should().ContainSingle().Which;
        decision.Outcome.Should().Be(AttendeeImportOutcome.AmbiguousEmailMatches);
        decision.AmbiguousUserIds.Should().BeEquivalentTo(new[] { firstOwner, secondOwner }.Distinct());
        decision.UnverifiedEmailIdToDelete.Should().BeNull();
        var result = await service.As(harness.Caller, Guid.NewGuid()).ApplyAsync(plan, new HashSet<Guid> { attendee.Id });

        result.AmbiguousSkipped.Should().Be(1);
        attendee.MatchedUserId.Should().BeNull();
        await harness.UserEmails.DidNotReceive().DeletePlainEmailAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await harness.Provisioning.DidNotReceive().FindOrCreateUserByEmailAsync(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ContactSource>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Plan_AttendeeWithoutEmail_ClassifiedAsSkipNoEmail()
    {
        var harness = new PlanHarness();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_1",
            AttendeeEmail = null,
            AttendeeName = "Jane Doe",
            Status = TicketAttendeeStatus.Valid,
        });

        var plan = await harness.Service.BuildPlanAsync();

        plan.Decisions.Should().ContainSingle()
            .Which.Outcome.Should().Be(AttendeeImportOutcome.SkipNoEmail);
    }

    [HumansFact]
    public async Task Plan_SingleVerifiedMatch_ClassifiedAsAttachVerified()
    {
        var harness = new PlanHarness();
        var userId = Guid.NewGuid();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_v",
            AttendeeEmail = "jane@x.com",
            AttendeeName = "Jane Doe",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync("jane@x.com", true, true, Arg.Any<CancellationToken>())
            .Returns([UserEmailFixtures.Row(userId, "jane@x.com")]);
        harness.Users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(
                new User { Id = userId, MergedToUserId = null },
                [], [], null));

        var plan = await harness.Service.BuildPlanAsync();

        var decision = plan.Decisions.Single();
        decision.Outcome.Should().Be(AttendeeImportOutcome.AttachVerified);
        decision.TargetUserId.Should().Be(userId);
        decision.AttendeeName.Should().Be("Jane Doe");
    }

    [HumansFact]
    public async Task Plan_AttachVerified_FollowsMergedTombstone()
    {
        var harness = new PlanHarness();
        var deadId = Guid.NewGuid();
        var liveId = Guid.NewGuid();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_v",
            AttendeeEmail = "jane@x.com",
            AttendeeName = "Jane",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync("jane@x.com", true, true, Arg.Any<CancellationToken>())
            .Returns([UserEmailFixtures.Row(deadId, "jane@x.com")]);
        // The user read resolves the merge chain forward: asking for the merged-away id hands
        // back the surviving row.
        harness.Users.GetUserInfoAsync(deadId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = liveId }, [], [], null));

        var plan = await harness.Service.BuildPlanAsync();

        plan.Decisions.Single().TargetUserId.Should().Be(liveId);
    }

    [HumansFact]
    public async Task Plan_UnverifiedMatchOnly_ClassifiedAsDeleteUnverifiedThenCreate()
    {
        var harness = new PlanHarness();
        var squatterUserId = Guid.NewGuid();
        var unverifiedRowId = Guid.NewGuid();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_v",
            AttendeeEmail = "victim@x.com",
            AttendeeName = "Victim",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync("victim@x.com", true, true, Arg.Any<CancellationToken>())
            .Returns([]);
        harness.UserEmails.FindByAddressAsync("victim@x.com", true, false, Arg.Any<CancellationToken>())
            .Returns([UserEmailFixtures.Row(squatterUserId, "victim@x.com", verified: false, id: unverifiedRowId)]);

        var plan = await harness.Service.BuildPlanAsync();

        var decision = plan.Decisions.Single();
        decision.Outcome.Should().Be(AttendeeImportOutcome.DeleteUnverifiedThenCreate);
        decision.UnverifiedRowUserId.Should().Be(squatterUserId);
        decision.UnverifiedEmailIdToDelete.Should().Be(unverifiedRowId);
    }

    [HumansFact]
    public async Task Plan_NoUserEmailMatch_ClassifiedAsCreateNewUser()
    {
        var harness = new PlanHarness();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_v",
            AttendeeEmail = "fresh@x.com",
            AttendeeName = "Fresh Face",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync("fresh@x.com", true, true, Arg.Any<CancellationToken>())
            .Returns([]);
        harness.UserEmails.FindByAddressAsync("fresh@x.com", true, false, Arg.Any<CancellationToken>())
            .Returns([]);

        var plan = await harness.Service.BuildPlanAsync();

        var decision = plan.Decisions.Single();
        decision.Outcome.Should().Be(AttendeeImportOutcome.CreateNewUser);
        decision.AttendeeName.Should().Be("Fresh Face");
    }

    [HumansTheory]
    [Xunit.InlineData("buyer@x.com", "BUYER@x.com")]
    [Xunit.InlineData("buyer@gmail.com", "BUYER@googlemail.com")]
    [Xunit.InlineData("buyer@googlemail.com", "buyer@gmail.com")]
    public async Task Plan_SameEmailAttendees_BecomeOneDecision(string email, string alternate)
    {
        var harness = new PlanHarness();
        var leadId = Guid.NewGuid();
        var extra1 = Guid.NewGuid();
        var extra2 = Guid.NewGuid();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = leadId,
            VendorTicketId = "tkt_1",
            AttendeeEmail = email,
            AttendeeName = "Sara Smith",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.AddUnmatched(new TicketAttendee
        {
            Id = extra1,
            VendorTicketId = "tkt_2",
            AttendeeEmail = email,
            AttendeeName = "Sara S.",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.AddUnmatched(new TicketAttendee
        {
            Id = extra2,
            VendorTicketId = "tkt_3",
            // The lookup treats case and gmail/googlemail domain variants as the same address.
            AttendeeEmail = alternate,
            AttendeeName = "Sara Smith",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync(
                Arg.Any<string>(), true, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns([]);

        var plan = await harness.Service.BuildPlanAsync();

        plan.Decisions.Should().ContainSingle();
        var d = plan.Decisions[0];
        d.Outcome.Should().Be(AttendeeImportOutcome.CreateNewUser);
        d.AttendeeId.Should().Be(leadId);
        d.AdditionalAttendeeIds.Should().BeEquivalentTo([extra1, extra2]);
        d.ObservedNames.Should().BeEquivalentTo(new[] { "Sara Smith", "Sara S." });
        plan.TotalUnmatched.Should().Be(3);
    }

    [HumansFact]
    public async Task Plan_NoEmailAttendees_StayUngrouped()
    {
        var harness = new PlanHarness();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_a",
            AttendeeEmail = null,
            AttendeeName = "A",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_b",
            AttendeeEmail = "   ",
            AttendeeName = "B",
            Status = TicketAttendeeStatus.Valid,
        });

        var plan = await harness.Service.BuildPlanAsync();

        plan.Decisions.Should().HaveCount(2);
        plan.Decisions.Should().OnlyContain(d => d.Outcome == AttendeeImportOutcome.SkipNoEmail);
        plan.Decisions.Should().OnlyContain(d => d.AdditionalAttendeeIds == null);
    }

    [HumansFact]
    public async Task Plan_MultipleVerifiedMatches_ClassifiedAsAmbiguous()
    {
        var harness = new PlanHarness();
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        harness.AddUnmatched(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_v",
            AttendeeEmail = "shared@x.com",
            Status = TicketAttendeeStatus.Valid,
        });
        harness.UserEmails.FindByAddressAsync("shared@x.com", true, true, Arg.Any<CancellationToken>())
            .Returns([UserEmailFixtures.Row(u1, "shared@x.com"), UserEmailFixtures.Row(u2, "shared@x.com")]);

        var plan = await harness.Service.BuildPlanAsync();

        var decision = plan.Decisions.Single();
        decision.Outcome.Should().Be(AttendeeImportOutcome.AmbiguousEmailMatches);
        decision.AmbiguousUserIds.Should().BeEquivalentTo([u1, u2]);
    }
}

internal sealed class PlanHarness
{
    public ITicketRepository TicketRepo { get; } = Substitute.For<ITicketRepository>();
    public IUserEmailService UserEmails { get; } = Substitute.For<IUserEmailService>();
    public IAccountProvisioningService Provisioning { get; } = Substitute.For<IAccountProvisioningService>();
    public IUserService Users { get; } = Substitute.For<IUserService>();
    public ISettingsService Shifts { get; } = Substitute.For<ISettingsService>();
    public IAuditLogService Audit { get; } = Substitute.For<IAuditLogService>();
    public FakeClock Clock { get; } = new(Instant.FromUtc(2026, 5, 13, 12, 0));

    private readonly List<TicketAttendee> _unmatched = [];

    public PlanHarness()
    {
        TicketRepo.GetSyncStateAsync(Arg.Any<CancellationToken>())
            .Returns(new TicketSyncState { Id = 1, VendorEventId = "evt_active" });
        TicketRepo.GetUnmatchedActiveAttendeesAsync(
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => _unmatched);
    }

    public void AddUnmatched(TicketAttendee a) => _unmatched.Add(a);

    public AttendeeContactImportService Service => new(
        TicketRepo, UserEmails, Provisioning, Users, Audit, Clock,
        TestTicketsCaller.Create(Caller), NullLogger<AttendeeContactImportService>.Instance);

    public FakeCurrentUserContext Caller { get; } = new();
}
