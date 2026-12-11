using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Services.Dtos;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Tickets.Tests.Services.Checkout;

/// <summary>2027 checkout tickets keep their holders' EventParticipation in step.</summary>
public sealed class TicketCheckoutServiceParticipationTests : CheckoutServiceFixture
{
    [HumansFact]
    public async Task Issue_PaidOrder_RecordsTicketed()
    {
        await PaidAdultAsync();

        (await ParticipationOfAsync(_buyerId)).Should().BeEquivalentTo(new
        {
            Status = ParticipationStatus.Ticketed,
            Source = ParticipationSource.TicketSync,
        });
    }

    [HumansFact]
    public async Task Issue_NotAttendingDeclared_SupersedesDeclaration()
    {
        await _participations.DeclareNotAttendingAsync(_buyerId, _event.Id);

        await PaidAdultAsync();

        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Void_LastTicket_ClearsTicketed()
    {
        var adult = await PaidAdultAsync();
        (await ParticipationOfAsync(_buyerId)).Should().NotBeNull();

        (await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Stolen card", 0)).Refusal.Should().BeNull();

        (await ParticipationOfAsync(_buyerId)).Should().BeNull();
    }

    [HumansFact]
    public async Task Void_AttendedHolder_StaysAttended()
    {
        var adult = await PaidAdultAsync();
        await _participations.RecordParticipationAsync(_buyerId, _event.Id, ParticipationStatus.Attended, Now);

        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Stolen card", 0);
        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Attended);
    }

    [HumansFact]
    public async Task Void_AdminBackfillRow_KeepsRow()
    {
        await _participations.BackfillParticipationsAsync(_event.Id, [(_buyerId, ParticipationStatus.Ticketed)], _adminId);
        var adult = await PaidAdultAsync();

        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Stolen card", 0);
        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(_buyerId)).Should().BeEquivalentTo(new
        {
            Status = ParticipationStatus.Ticketed,
            Source = ParticipationSource.AdminBackfill,
        });
    }

    [HumansFact]
    public async Task Sweep_UserDeclared_KeepsDeclaration()
    {
        var declared = Guid.NewGuid();
        await _participations.DeclareNotAttendingAsync(declared, _event.Id);
        await PaidAdultAsync();

        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(declared)).Should().BeEquivalentTo(new
        {
            Status = ParticipationStatus.NotAttending,
            Source = ParticipationSource.UserDeclared,
        });
    }

    [HumansFact]
    public async Task Restore_VoidedTicket_RecordsTicketed()
    {
        var adult = await PaidAdultAsync();
        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Wrong ticket", 0);

        (await _service.As(Caller, _adminId).RestoreTicketAsync(adult.Id, "Voided the wrong one")).Refusal.Should().BeNull();

        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Rename_ToAnotherPerson_MovesTicketed()
    {
        var adult = await PaidAdultAsync();
        var newHolder = Guid.NewGuid();
        _provisioning.FindOrCreateUserByEmailAsync("cy@example.com", null, ContactSource.Manual, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(newHolder, Created: true));

        (await _service.As(Caller, _adminId).RenameTicketAsync(adult.Id, "Cy", "cy@example.com", "Gave it to a friend", false))
            .Refusal.Should().BeNull();

        (await ParticipationOfAsync(_buyerId)).Should().BeNull();
        (await ParticipationOfAsync(newHolder))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Resale_Sold_MovesTicketed()
    {
        await OfferedTicketAsync();
        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Ticketed, "an offered ticket is still held");

        await BuyPaidOrderAsync(Buy(), _otherBuyerId);

        (await ParticipationOfAsync(_buyerId)).Should().BeNull();
        (await ParticipationOfAsync(_otherBuyerId))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Companion_Issued_RecordsCompanionTicketed()
    {
        var adult = await PaidAdultAsync();
        var companion = Human("cy@example.com", "Cy", "Ruiz");

        (await _service.As(Caller, _adminId).IssueCompanionAsync(adult.Id, "Cy Ruiz", "cy@example.com", "Carer", false)).Refusal.Should().BeNull();

        (await ParticipationOfAsync(companion))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task CancelEvent_Swept_ClearsTicketed()
    {
        await PaidAdultAsync();

        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");
        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(_buyerId)).Should().BeNull();
    }

    [HumansFact]
    public async Task Erasure_TicketsVoided_RetainsParticipation()
    {
        await PaidAdultAsync();
        _resolved[_buyerId] = UserInfo.Create(new User { Id = _buyerId, State = UserState.Deleted }, [], [], null);

        await _service.EraseForUserAsync(_buyerId, CancellationToken.None);
        await _service.ReconcileOpenOrdersAsync();

        _repo.Tickets.Should().OnlyContain(t => t.State == TicketCheckoutTicketState.Void);
        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Sweep_MergedAwayHolder_RecordsSurvivor()
    {
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _resolved[mergedAway] = UserInfo.Create(new User { Id = survivor, BurnerName = "Moth" }, [], [], null);
        AddTicket(holder: mergedAway);

        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(survivor))!.Status.Should().Be(ParticipationStatus.Ticketed);
        (await ParticipationOfAsync(mergedAway)).Should().BeNull();
    }

    [HumansFact]
    public async Task Sweep_MissedReconcile_Heals()
    {
        var holder = Guid.NewGuid();
        var stale = Guid.NewGuid();
        AddTicket(holder: holder);
        AddTicket(holder: stale, state: TicketCheckoutTicketState.Void);
        await _participations.RecordParticipationAsync(stale, _event.Id, ParticipationStatus.Ticketed, null);

        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(holder))!.Status.Should().Be(ParticipationStatus.Ticketed);
        (await ParticipationOfAsync(stale)).Should().BeNull();
    }

    [HumansFact]
    public async Task Sweep_InactiveEventVendorHolder_KeepsTicketed()
    {
        _vendorSettings.EventId = "ev_2028";
        _vendorSettings.ApiKey = "key";
        _settings.GetActiveEventSettings().Returns(_event with { Id = Guid.NewGuid(), Year = 2028 });
        var vendorOnly = Guid.NewGuid();
        await _participations.RecordParticipationAsync(vendorOnly, _event.Id, ParticipationStatus.Ticketed, null);
        AddTicket(holder: _buyerId);

        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(vendorOnly)).Should().BeEquivalentTo(new
        {
            Status = ParticipationStatus.Ticketed,
            Source = ParticipationSource.TicketSync,
        });
    }

    [HumansFact]
    public async Task Void_VendorTicketStillValid_KeepsTicketed()
    {
        _vendorSettings.EventId = "ev_2027";
        _vendorSettings.ApiKey = "key";
        _vendorTickets.GetMatchedAttendeesForEventAsync("ev_2027", Arg.Any<CancellationToken>())
            .Returns([new MatchedAttendeeRow(_buyerId, TicketAttendeeStatus.Valid, null)]);
        var adult = await PaidAdultAsync();

        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Bought twice", 0);
        await _service.ReconcileOpenOrdersAsync();

        (await ParticipationOfAsync(_buyerId))!.Status.Should().Be(ParticipationStatus.Ticketed);
    }
}
