using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Grants.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Controllers;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Services.Checkout;
using Humans.Users.Contracts;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Tickets.Tests.Services.Checkout;

public sealed class TicketCheckoutServiceTeamToolsTests : CheckoutServiceFixture
{
    [HumansFact]
    public async Task Void_WithRefund_RefundsFirst()
    {
        var adult = await PaidAdultAsync();

        (await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Double charged", 22500)).Refusal.Should().BeNull();

        adult.State.Should().Be(TicketCheckoutTicketState.Void);
        await _platform.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.AmountMinor == 22500), Arg.Any<CancellationToken>());
        _repo.Events.Should().Contain(e => e.Kind == TicketCheckoutOrderEventKind.Voided && e.Detail.Contains("225.00 refunded"));
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketCheckoutTicketVoided, Arg.Any<string>(), adult.OrderId,
            Arg.Is<string>(d => d.Contains("refunding 225.00", StringComparison.Ordinal)), _adminId, _buyerId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task Void_NoRefund_SaysNoMoneyBack()
    {
        var adult = await PaidAdultAsync();

        (await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Fraud", 0)).Refusal.Should().BeNull();

        await _platform.DidNotReceive().RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        _repo.Events.Should().Contain(e => e.Kind == TicketCheckoutOrderEventKind.Voided && e.Detail.Contains("no money goes back"));
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketCheckoutTicketVoided, Arg.Any<string>(), adult.OrderId,
            Arg.Is<string>(d => d.Contains("with no refund", StringComparison.Ordinal)), _adminId, _buyerId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task Void_RefundTurnedDown_KeepsTicket()
    {
        var adult = await PaidAdultAsync();

        (await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Too much", 22501)).Refusal.Should().EndWith("Nothing was voided.");
        _platform.RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>())
            .Returns(new RefundResult(RefundState.Failed, null, "card expired"));
        (await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Declined", 22500)).Refusal
            .Should().Contain("card expired").And.EndWith("Nothing was voided.");

        adult.State.Should().Be(TicketCheckoutTicketState.Valid);
        await _audit.DidNotReceive().LogAsync(TicketsAuditActions.TicketCheckoutTicketVoided, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Restore_VoidedTicket_IsAudited()
    {
        var adult = await PaidAdultAsync();
        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Wrong ticket", 0);

        (await _service.As(Caller, _adminId).RestoreTicketAsync(adult.Id, "Voided the wrong one")).Refusal.Should().BeNull();

        adult.State.Should().Be(TicketCheckoutTicketState.Valid);
        adult.VoidedAt.Should().BeNull();
        _repo.Events.Should().Contain(e => e.Kind == TicketCheckoutOrderEventKind.Restored && e.ActorUserId == _adminId);
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketOverride, Arg.Any<string>(), adult.OrderId,
            Arg.Is<string>(d => d.StartsWith("Override:", StringComparison.Ordinal)), _adminId, _buyerId, AuditSubjectTypes.User);
        (await _service.As(Caller, _adminId).RestoreTicketAsync(adult.Id, "Again")).Refusal.Should().Be("Only a voided ticket can be restored.");
    }

    [HumansFact]
    public async Task Restore_HolderHasOtherTicket_IsRefused()
    {
        var adult = await PaidAdultAsync();
        await _service.As(Caller, _adminId).VoidTicketAsync(adult.Id, "Rebought", 0);
        await BuyPaidOrderAsync(Buy(), _buyerId);

        (await _service.As(Caller, _adminId).RestoreTicketAsync(adult.Id, "Oops")).Refusal
            .Should().Be("The holder already holds another ticket for this event.");
        adult.State.Should().Be(TicketCheckoutTicketState.Void);
    }

    [HumansFact]
    public async Task OverrideRename_ClassPricedTicket_IsAudited()
    {
        _grants.GetActiveGrantsAsync(_buyerId, Arg.Any<CancellationToken>())
            .Returns([new ActiveGrantInfo(LowIncomeProgram, _event.Id, Now)]);
        var ticket = await PaidAdultAsync();
        var newHolder = Guid.NewGuid();
        _provisioning.FindOrCreateUserByEmailAsync("cy@example.com", null, ContactSource.Manual, Arg.Any<CancellationToken>())
            .Returns(new AccountProvisioningResult(newHolder, Created: true));

        (await _service.As(Caller, _adminId).RenameTicketAsync(ticket.Id, "Cy", "cy@example.com", "Board agreed", true))
            .Refusal.Should().BeNull();

        ticket.HolderUserId.Should().Be(newHolder);
        await _audit.Received(2).LogAsync(TicketsAuditActions.TicketOverride, Arg.Any<string>(), ticket.OrderId,
            Arg.Is<string>(d => d.StartsWith("Override:", StringComparison.Ordinal)), _adminId, Arg.Any<Guid?>(), AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task OverrideCompanion_PastCapacity_IsAudited()
    {
        var adult = await PaidAdultAsync();
        _ticketing.Capacity = 1;

        (await _service.As(Caller, _adminId).IssueCompanionAsync(adult.Id, "Helper Ruiz", null, "Carer", false)).Succeeded.Should().BeFalse();
        (await _service.As(Caller, _adminId).IssueCompanionAsync(adult.Id, "Helper Ruiz", null, "Carer", true)).Refusal.Should().BeNull();

        _repo.Tickets.Should().ContainSingle(t => t.Kind == TicketHolderKind.Companion);
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketOverride, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), _adminId, _buyerId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task TeamWithdraw_BuyerPaying_IsRefused()
    {
        var adult = await OfferedTicketAsync();
        var offer = _repo.Offers.Single();
        offer.State = TicketResaleOfferState.Reserved;
        (await _service.As(Caller, _adminId).WithdrawOfferForHolderAsync(offer.Id, "Holder asked by phone")).Succeeded.Should().BeFalse();

        offer.State = TicketResaleOfferState.Open;
        (await _service.As(Caller, _adminId).WithdrawOfferForHolderAsync(offer.Id, "Holder asked by phone")).Refusal.Should().BeNull();

        offer.State.Should().Be(TicketResaleOfferState.Withdrawn);
        adult.State.Should().Be(TicketCheckoutTicketState.Valid);
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketResaleWithdrawnByTeam, Arg.Any<string>(), adult.OrderId,
            Arg.Any<string>(), _adminId, _buyerId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task CancelEvent_PaidOrders_RefundedOnce()
    {
        _ticketing.ChildTypes = [new TicketChildType { Name = "Child", UnderAge = 13, PriceMinor = 5000 }];
        var first = await BuyPaidOrderAsync(Buy(donation: 1000) with { Children = [new("Kid García", null)] }, _buyerId);
        var second = await BuyPaidOrderAsync(Buy(), _otherBuyerId);
        _email.ClearReceivedCalls();

        (await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm")).Refusal.Should().BeNull();
        _ticketing.Mode.Should().Be(TicketSalesMode.Closed);
        (await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Again")).Succeeded.Should().BeFalse();
        (await _service.GetCancellationProgressAsync(_ticketing.Id))!.ToDo.Should().Be(2);

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        _repo.Tickets.Should().OnlyContain(t => t.State == TicketCheckoutTicketState.Void);
        await _platform.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.PlatformOrderId == first.PlatformOrderId && r.AmountMinor == 27500),
            Arg.Any<CancellationToken>());
        await _platform.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.PlatformOrderId == second.PlatformOrderId && r.AmountMinor == 22500),
            Arg.Any<CancellationToken>());
        await _email.Received(2).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "ticket_event_cancelled"), Arg.Any<CancellationToken>());
        _repo.Events.Count(e => e.Kind == TicketCheckoutOrderEventKind.EventCancelled).Should().Be(2);
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketSalesEventCancelled, Arg.Any<string>(), _ticketing.Id,
            Arg.Any<string>(), _adminId, Arg.Any<Guid?>(), Arg.Any<string?>());

        var progress = (await _service.GetCancellationProgressAsync(_ticketing.Id))!;
        progress.ToDo.Should().Be(0);
        progress.LiveTickets.Should().Be(0);
        progress.StillRefundableMinor.Should().Be(0);
        progress.DonationsMinor.Should().Be(1000);
        (progress.TicketMoneyMinor - progress.ChargedBackMinor - progress.RefundedMinor - progress.InFlightMinor - progress.StillRefundableMinor)
            .Should().Be(0);
    }

    [HumansFact]
    public async Task CancelEvent_ResaleSeller_IsNotToldNoRefund()
    {
        var old = await OfferedTicketAsync();

        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");
        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        await _delivery.DidNotReceiveWithAnyArgs().ResaleUnsoldAsync(default);
        _repo.Events.Should().NotContain(e => e.Kind == TicketCheckoutOrderEventKind.ResaleUnsold);
        _repo.Offers.Single().State.Should().Be(TicketResaleOfferState.Withdrawn);
        _repo.Tickets.Single(t => t.Id == old.Id).State.Should().Be(TicketCheckoutTicketState.Void);
    }

    [HumansFact]
    public async Task EveningBatch_CancelledEvent_IsSkipped()
    {
        var old = await OfferedTicketAsync();
        var buyer = await BuyPaidOrderAsync(Buy(), _otherBuyerId);
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");
        await _service.ReconcileOpenOrdersAsync();
        _platform.ClearReceivedCalls();
        _audit.ClearReceivedCalls();

        (await RefundBatchAsync()).Should().Be(new ResaleRefundBatch(0, 0, 0, 0));

        await _platform.DidNotReceive().RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        _repo.Offers.Single().RefundId.Should().BeNull("nothing is held back: the cancellation already refunded the seller");
        _repo.Refunds.Select(r => r.Refund).Where(r => r.OrderId == old.OrderId || r.OrderId == buyer.Id)
            .Should().HaveCount(2).And.OnlyContain(r => r.AmountMinor == 22500 && r.State != RefundState.Failed);
        await _audit.DidNotReceive().LogAsync(TicketsAuditActions.TicketCheckoutNeedsAttention, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task CancelEvent_RefundTurnedDown_IsNotRetried()
    {
        await BuyPaidOrderAsync(Buy(), _buyerId);
        _platform.RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>())
            .Returns(new RefundResult(RefundState.Failed, null, "card closed"));
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        await _platform.Received(1).RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        var progress = (await _service.GetCancellationProgressAsync(_ticketing.Id))!;
        progress.ToDo.Should().Be(0);
        progress.StillRefundableMinor.Should().Be(22500);
        progress.RefundsSince.Should().ContainSingle(r => r.State == RefundState.Failed && r.AmountMinor == 22500);
        _repo.Events.Should().ContainSingle(e => e.Kind == TicketCheckoutOrderEventKind.EventCancelled && e.Detail.Contains("by hand"));
        await _email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "ticket_event_cancelled"
            && m.HtmlBody.Contains("Tickets_Cancel_Email_RefundByHand")), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(TicketsAuditActions.TicketCheckoutNeedsAttention, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Is<string>(d => d.Contains("card closed")), Arg.Any<string>());
    }

    [HumansFact]
    public async Task CancelEventAsync_RefundFailsDuringRefresh_UsesManualNotice()
    {
        await BuyPaidOrderAsync(Buy(), _buyerId);
        _platform.RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>())
            .Returns(new RefundResult(RefundState.Pending, "re_1", null),
                new RefundResult(RefundState.Failed, "re_1", "Card closed"));
        _email.ClearReceivedCalls();
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        _repo.Refunds.Should().ContainSingle().Which.Refund.State.Should().Be(RefundState.Failed);
        await _email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "ticket_event_cancelled"
            && m.HtmlBody.Contains("Tickets_Cancel_Email_RefundByHand")), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelEventAsync_ManualRefund_UsesManualNotice(bool retry)
    {
        var order = await BuyPaidOrderAsync(Buy(), _buyerId);
        var manualUrl = new Uri("https://payments.example/refund");
        _platform.RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>())
            .Returns(new RefundResult(RefundState.ManualRequired, null, "Bank transfer", manualUrl));
        _email.ClearReceivedCalls();
        if (retry)
            _email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new InvalidOperationException("outbox down")), Task.CompletedTask);
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        var notices = _email.ReceivedCalls().Select(c => c.GetArguments()[0]).OfType<EmailMessage>()
            .Where(m => string.Equals(m.TemplateName, "ticket_event_cancelled", StringComparison.Ordinal)).ToList();
        notices.Should().HaveCount(retry ? 2 : 1);
        notices.Should().OnlyContain(m => m.HtmlBody.Contains("Tickets_Cancel_Email_RefundByHand"));
        notices.Select(m => m.DeliveryId).Distinct().Should().ContainSingle();
        _repo.Refunds.Should().ContainSingle().Which.Refund.State.Should().Be(RefundState.ManualRequired);
        _repo.Refunds.Single().Refund.ManualRefundUrl.Should().Be(manualUrl.ToString());
        await _platform.Received(1).RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        order.CancellationEmailedAt.Should().NotBeNull();
        var progress = (await _service.GetCancellationProgressAsync(_ticketing.Id))!;
        progress.ToDo.Should().Be(0);
        progress.InFlightMinor.Should().Be(22500);
        _repo.Events.Where(e => e.Kind == TicketCheckoutOrderEventKind.EventCancelled)
            .Should().OnlyContain(e => e.Detail.Contains("by hand"));
    }

    [HumansFact]
    public async Task CancelEvent_EmailFails_IsSentNextRun()
    {
        await BuyPaidOrderAsync(Buy(), _buyerId);
        _email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("outbox down")), Task.CompletedTask);
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        (await _service.GetCancellationProgressAsync(_ticketing.Id))!.ToDo.Should().Be(1);
        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        await _platform.Received(1).RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        var sent = _email.ReceivedCalls().Select(c => c.GetArguments()[0]).OfType<EmailMessage>()
            .Where(m => string.Equals(m.TemplateName, "ticket_event_cancelled", StringComparison.Ordinal)).ToList();
        sent.Should().HaveCount(2);
        sent.Should().OnlyContain(m => m.HtmlBody.Contains("Tickets_Cancel_Email_Refund") && m.DeliveryId == sent[0].DeliveryId);
        (await _service.GetCancellationProgressAsync(_ticketing.Id))!.ToDo.Should().Be(0);
    }

    [HumansFact]
    public async Task CancelEvent_DonationOnlyOrder_GetsNoRefund()
    {
        await BuyPaidOrderAsync(Buy(forSelf: false, donation: 5000), _buyerId);
        _email.ClearReceivedCalls();
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        await _platform.DidNotReceive().RefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>());
        await _email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "ticket_event_cancelled"
            && m.HtmlBody.Contains("Tickets_Cancel_Email_Donation") && !m.HtmlBody.Contains("Tickets_Cancel_Email_Refund")),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CancelledEvent_SettingsOrResale_AreRefused()
    {
        var adult = await PaidAdultAsync();
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");
        await _service.ReconcileOpenOrdersAsync();

        (await _service.As(Caller, _adminId).SetResaleOpenAsync(_ticketing.Id, true)).Succeeded.Should().BeFalse();
        (await _service.As(Caller, _adminId).RestoreTicketAsync(adult.Id, "Oops")).Refusal.Should().Be("The event is cancelled; its tickets stay void.");
    }

    [HumansFact]
    public async Task CancelEvent_ResaleBuyerPaying_Waits()
    {
        var adult = await OfferedTicketAsync();
        _repo.Offers.Single().State = TicketResaleOfferState.Reserved;
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();

        adult.State.Should().Be(TicketCheckoutTicketState.Offered);
        (await _service.GetCancellationProgressAsync(_ticketing.Id))!.ToDo.Should().Be(1);
    }

    [HumansFact]
    public async Task CancelEvent_TeamRefundAfter_LeavesRestOwed()
    {
        _ticketing.ChildTypes = [new TicketChildType { Name = "Child", UnderAge = 13, PriceMinor = 5000 }];
        var order = await BuyPaidOrderAsync(Buy() with { Children = [new("Kid García", null)] }, _buyerId);
        var child = _repo.Tickets.Single(t => t.Kind == TicketHolderKind.Child);
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");
        (await _service.As(Caller, _adminId).VoidTicketAsync(child.Id, "Asked first", 5000)).Refusal.Should().BeNull();

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        await _platform.Received(1).RefundAsync(Arg.Is<RefundRequest>(r => r.PlatformOrderId == order.PlatformOrderId && r.AmountMinor == 22500),
            Arg.Any<CancellationToken>());
        var progress = (await _service.GetCancellationProgressAsync(_ticketing.Id))!;
        progress.ToDo.Should().Be(0);
        progress.StillRefundableMinor.Should().Be(0);
    }

    [HumansFact]
    public async Task CancelEvent_RefundCannotStart_IsRecordedFailed()
    {
        var order = await BuyPaidOrderAsync(Buy(), _buyerId);
        order.PlatformOrderId = null;
        _email.ClearReceivedCalls();
        await _service.As(Caller, _adminId).CancelEventAsync(_ticketing.Id, "Storm");

        await _service.ReconcileOpenOrdersAsync();
        await _service.ReconcileOpenOrdersAsync();

        _repo.Refunds.Should().ContainSingle(r => r.Refund.OrderId == order.Id && r.Refund.State == RefundState.Failed);
        await _email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        _repo.Events.Should().ContainSingle(e => e.Kind == TicketCheckoutOrderEventKind.EventCancelled && e.Detail.Contains("by hand"));
        (await _service.GetCancellationProgressAsync(_ticketing.Id))!.ToDo.Should().Be(0);
    }

    [HumansFact]
    public async Task Void_Suggestion_StaysWithinRefundable()
    {
        _ticketing.ChildTypes = [new TicketChildType { Name = "Child", UnderAge = 13, PriceMinor = 5000 }];
        var order = await BuyPaidOrderAsync(Buy() with { Children = [new("Kid García", null)] }, _buyerId);
        var adult = _repo.Tickets.Single(t => t.Kind == TicketHolderKind.Adult);
        var child = _repo.Tickets.Single(t => t.Kind == TicketHolderKind.Child);

        var detail = (await _service.GetOrderDetailAsync(order.Id))!;
        detail.VoidRefundMinor(adult).Should().Be(27500);
        detail.VoidRefundMinor(child).Should().Be(5000);

        await _service.As(Caller, _adminId).RefundAsync(order.Id, 25000, "Partly back");
        (await _service.GetOrderDetailAsync(order.Id))!.VoidRefundMinor(adult).Should().Be(2500);
    }

    [HumansTheory]
    [InlineData("Pending", -1, false)]
    [InlineData("Pending", 1, true)]
    [InlineData("Processing", 1, false)]
    [InlineData("Expired", -1, true)]
    public void StuckOffers_OrderGone_ListsReservedOffer(string state, int hoursPastHold, bool stuck)
    {
        var holding = new TicketCheckoutOrder { Id = Guid.NewGuid(), State = Enum.Parse<TicketCheckoutOrderState>(state), ExpiresAt = Now - Duration.FromHours(hoursPastHold) };
        var offer = new TicketResaleOffer { Id = Guid.NewGuid(), State = TicketResaleOfferState.Reserved, ReservedByOrderId = holding.Id };
        var model = new ResaleViewModel(_ticketing.Id, "Event", _ticketing, [],
            new Dictionary<Guid, TicketCheckoutOrder> { [holding.Id] = holding }, Now);

        model.IsStuck(offer).Should().Be(stuck);
    }
}
