using System.Globalization;
using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Domain.Checkout;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.Services;

/// <summary>Member-facing copy renders in the recipient's culture.</summary>
internal sealed class TicketsEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<TicketsResource> localizer,
    ILogger<TicketsEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    /// <summary>Always English, to the ticketing team's mailbox: what the daily reconciliation found wrong.</summary>
    public EmailMessage ReconciliationAlert(IReadOnlyList<string> findings, string reconUrl)
    {
        var fullUrl = $"{_settings.BaseUrl.TrimEnd('/')}{(reconUrl.StartsWith('/') ? "" : "/")}{reconUrl}";
        var items = string.Concat(findings.Select(f => $"<li>{WebUtility.HtmlEncode(f)}</li>"));
        return new EmailMessage(
            TicketConstants.TicketsTeamEmail, "Ticket team", UserId: null,
            "Ticket reconciliation needs a look",
            $"""
                <p>Last night's ticket reconciliation found money that does not add up:</p>
                <ul>{items}</ul>
                <p>Research each difference on the reconciliation page:
                <a href="{WebUtility.HtmlEncode(fullUrl)}">Open reconciliation</a></p>
                <p>This mail repeats every night until the reconciliation balances.</p>
                """,
            "ticket_reconciliation_alert", MessageCategory.System);
    }

    /// <summary>
    /// Always English, to the ticketing team's mailbox: a chargeback just opened or grew (<paramref name="reminder"/>
    /// false, one order), or the daily list of those still open.
    /// </summary>
    public EmailMessage ChargebackAlert(IReadOnlyList<ChargebackMail> chargebacks, bool reminder)
    {
        var baseUrl = _settings.BaseUrl.TrimEnd('/');
        var items = string.Concat(chargebacks.Select(c => $"""
            <li><a href="{WebUtility.HtmlEncode($"{baseUrl}/Tickets/Admin/Sales/Order/{c.OrderId}")}">Order {WebUtility.HtmlEncode(c.Reference)}</a>,
            {WebUtility.HtmlEncode(c.EventName)}: {WebUtility.HtmlEncode(FormatMinor(c.ChargedBackMinor))} {WebUtility.HtmlEncode(c.Currency)} taken back
            by the bank of {WebUtility.HtmlEncode(c.BuyerName)} ({WebUtility.HtmlEncode(c.BuyerEmail)}).
            Tickets: {(c.Tickets.Count == 0 ? "none" : WebUtility.HtmlEncode(string.Join(", ", c.Tickets)))}</li>
            """));
        var (subject, intro, repeat) = reminder
            ? ($"{chargebacks.Count} ticket chargeback(s) still open",
                "These chargebacks are still open and their orders still hold working tickets:",
                "This mail repeats every day while a chargeback stays open and its order holds a working ticket.")
            : ($"Ticket chargeback on order {chargebacks[0].Reference}",
                "A buyer's bank took money back from a ticket order:",
                "A reminder follows every day while it stays open.");
        return new EmailMessage(
            TicketConstants.TicketsTeamEmail, "Ticket team", UserId: null, subject,
            $"""
                <p>{intro}</p>
                <ul>{items}</ul>
                <p>The tickets keep working until the team decides: follow the chargeback procedure on each order.</p>
                <p>{repeat}</p>
                """,
            reminder ? "ticket_chargeback_reminder" : "ticket_chargeback_alert", MessageCategory.System);
    }

    private static string FormatMinor(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The invited person may have no account yet, so it goes to the address the holder typed.</summary>
    public EmailMessage ResaleInvitation(
        string toEmail, string holderName, string eventName, string claimUrl, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            return new EmailMessage(
                toEmail, null, null,
                localizer["Tickets_Resale_Email_Invite_Subject", eventName],
                localizer["Tickets_Resale_Email_Invite_Body", WebUtility.HtmlEncode(holderName), WebUtility.HtmlEncode(eventName), WebUtility.HtmlEncode(claimUrl)],
                "ticket_resale_invitation", MessageCategory.Ticketing);
        }
    }

    /// <summary>
    /// One per ticket holder with an email, to the holder, carrying the tickets that ride on theirs (children). System:
    /// a ticket is not optional mail.
    /// </summary>
    public EmailMessage TicketIssued(IssuedTicketMail ticket, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var eventName = WebUtility.HtmlEncode(ticket.EventName);
            var boughtBy = ticket.BuyerName is { } buyer
                ? $"<p>{localizer["Tickets_Delivery_Ticket_BoughtBy", WebUtility.HtmlEncode(buyer)]}</p>"
                : string.Empty;
            var orderedCards = ticket.Tickets.Take(1).Concat(ticket.Tickets.Skip(1)
                .OrderBy(card => card.Kind).ThenBy(card => card.IssuedAt));
            var cards = string.Concat(orderedCards.Select(card => $"""
                <div style="border: 2px dashed #c9a96e; border-radius: 12px; padding: 20px; margin: 20px 0; text-align: center; background: #ffffff;">
                    <div style="font-size: 12px; letter-spacing: 0.15em; text-transform: uppercase; color: #8b7355;">{eventName}</div>
                    <div style="font-family: Georgia, serif; font-size: 24px; color: #3d2b1f; margin: 6px 0 2px 0;">{WebUtility.HtmlEncode(card.HolderName)}</div>
                    <div style="font-size: 14px; color: #6b5a4e;">{WebUtility.HtmlEncode(localizer[$"Tickets_Delivery_Kind_{card.Kind}"].Value)}</div>
                    <img src="{WebUtility.HtmlEncode(card.CodeImageUrl.ToString())}" width="240" height="240" alt="{WebUtility.HtmlEncode(card.Barcode)}" style="display: block; margin: 16px auto; width: 240px; height: 240px;">
                    <div style="font-family: monospace; font-size: 16px; letter-spacing: 0.1em;">{WebUtility.HtmlEncode(card.Barcode)}</div>
                </div>
                """));
            var riders = ticket.Tickets.Count > 1
                ? $"<p>{localizer["Tickets_Delivery_Ticket_Riders"].Value}</p>"
                : string.Empty;
            var body = $"""
                <h2>{localizer["Tickets_Delivery_Ticket_Heading", eventName]}</h2>
                <p>{localizer["Tickets_Delivery_Ticket_Intro", WebUtility.HtmlEncode(ticket.HolderName)]}</p>
                {boughtBy}
                {riders}
                {cards}
                <p>{localizer["Tickets_Delivery_Ticket_AtTheGate"].Value}</p>
                <p><a href="{WebUtility.HtmlEncode(ticket.MyTicketsUrl.ToString())}">{localizer["Tickets_Delivery_Ticket_Open"].Value}</a></p>
                <h3>{localizer["Tickets_Delivery_Rules_Heading"].Value}</h3>
                <ul>
                    <li>{localizer["Tickets_Delivery_Rules_Named"].Value}</li>
                    <li>{localizer["Tickets_Delivery_Rules_NoPassingOn"].Value}</li>
                    <li>{localizer["Tickets_Delivery_Rules_Resale"].Value}</li>
                    <li>{localizer["Tickets_Delivery_Rules_Private"].Value}</li>
                </ul>
                """;
            return new EmailMessage(
                ticket.HolderEmail, ticket.HolderName, ticket.HolderUserId,
                localizer["Tickets_Delivery_Ticket_Subject", ticket.EventName],
                body, "ticket_issued", MessageCategory.System, Culture: culture, DeliveryId: ticket.DeliveryId, Urgent: true);
        }
    }

    /// <summary>A plain receipt to the buyer, never an invoice: the ticket part with its VAT, each donation without.</summary>
    public EmailMessage OrderReceipt(OrderReceiptMail receipt, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var rows = string.Concat(receipt.Lines.Select(line =>
            {
                var label = line.Kind == OrderLineKind.Ticket
                    ? localizer["Tickets_Delivery_Receipt_TicketLine", WebUtility.HtmlEncode(line.HolderName ?? string.Empty), (line.VatRate * 100m).ToString("0.##", CultureInfo.CurrentCulture)]
                    : localizer["Tickets_Delivery_Receipt_DonationLine", WebUtility.HtmlEncode(line.DonationPurpose ?? localizer["Tickets_Buy_Purpose_General"].Value)];
                return $"<tr><td>{label}</td><td style=\"text-align: right;\">{Money(line.AmountMinor)}</td></tr>";
            }));
            var refunded = receipt.RefundedMinor > 0
                ? $"<tr><td>{localizer["Tickets_Delivery_Receipt_Refunded"].Value}</td><td style=\"text-align: right;\">-{Money(receipt.RefundedMinor)}</td></tr>"
                : string.Empty;
            var method = string.IsNullOrWhiteSpace(receipt.PaymentMethod)
                ? string.Empty
                : $"<br>{localizer["Tickets_Delivery_Receipt_Method", WebUtility.HtmlEncode(receipt.PaymentMethod)]}";
            var donationNote = receipt.Lines.Any(l => l.Kind == OrderLineKind.Donation)
                ? $"<p>{localizer["Tickets_Delivery_Receipt_DonationNote"].Value}</p>"
                : string.Empty;
            var body = $"""
                <h2>{localizer["Tickets_Delivery_Receipt_Heading", WebUtility.HtmlEncode(receipt.EventName)]}</h2>
                <p>{localizer["Tickets_Delivery_Receipt_Intro", WebUtility.HtmlEncode(receipt.BuyerName)]}</p>
                <p>{localizer["Tickets_Delivery_Receipt_Reference", WebUtility.HtmlEncode(receipt.Reference)]}<br>
                {localizer["Tickets_Delivery_Receipt_PaidOn", WebUtility.HtmlEncode(receipt.PaidOn.ToString("d", CultureInfo.CurrentCulture))]}{method}</p>
                <table style="width: 100%; border-collapse: collapse;">
                    <tbody>{rows}</tbody>
                    <tfoot>
                        <tr><th style="text-align: left;">{localizer["Tickets_Buy_Total"].Value}</th><th style="text-align: right;">{Money(receipt.TotalMinor)}</th></tr>
                        {refunded}
                    </tfoot>
                </table>
                {donationNote}
                <p>{localizer["Tickets_Delivery_Receipt_NotInvoice"].Value}</p>
                <p><a href="{WebUtility.HtmlEncode(receipt.OrderUrl.ToString())}">{localizer["Tickets_Delivery_Receipt_Open"].Value}</a></p>
                """;
            return new EmailMessage(
                receipt.BuyerEmail, receipt.BuyerName, receipt.BuyerUserId,
                localizer["Tickets_Delivery_Receipt_Subject", receipt.Reference],
                body, "ticket_order_receipt", MessageCategory.System, Culture: culture, DeliveryId: receipt.DeliveryId, Urgent: true);
        }
    }

    /// <summary>Sent a while after the ticket: a recruiting nudge, so it sits in the never-locked VolunteerUpdates opt-out.</summary>
    public EmailMessage JoinInvitation(
        Guid holderUserId, string holderEmail, string holderName, string eventName, Uri profileUrl, Uri shiftsUrl,
        Guid? deliveryId, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var body = $"""
                <h2>{localizer["Tickets_Delivery_Join_Heading", WebUtility.HtmlEncode(eventName)]}</h2>
                <p>{localizer["Tickets_Delivery_Join_Intro", WebUtility.HtmlEncode(holderName), WebUtility.HtmlEncode(eventName)]}</p>
                <p>{localizer["Tickets_Delivery_Join_Why"].Value}</p>
                <ol>
                    <li>{localizer["Tickets_Delivery_Join_StepProfile", WebUtility.HtmlEncode(profileUrl.ToString())]}</li>
                    <li>{localizer["Tickets_Delivery_Join_StepShifts", WebUtility.HtmlEncode(shiftsUrl.ToString())]}</li>
                </ol>
                <p>{localizer["Tickets_Delivery_Join_Closing"].Value}</p>
                """;
            return new EmailMessage(
                holderEmail, holderName, holderUserId,
                localizer["Tickets_Delivery_Join_Subject", eventName],
                body, "ticket_join_invitation", MessageCategory.VolunteerUpdates, Culture: culture, DeliveryId: deliveryId);
        }
    }

    /// <summary>
    /// To the buyer of each order of a cancelled event. System: it says their ticket is void and their money is coming
    /// back, which is not optional mail.
    /// </summary>
    public EmailMessage EventCancelled(
        Guid buyerUserId, string buyerEmail, string buyerName, string eventName, long refundMinor, bool refundByHand, bool hadDonation,
        string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var refund = refundMinor > 0
                ? $"<p>{localizer[refundByHand ? "Tickets_Cancel_Email_RefundByHand" : "Tickets_Cancel_Email_Refund", Money(refundMinor)]}</p>"
                : string.Empty;
            var donation = hadDonation ? $"<p>{localizer["Tickets_Cancel_Email_Donation"].Value}</p>" : string.Empty;
            var body = $"""
                {localizer["Tickets_Cancel_Email_Body", WebUtility.HtmlEncode(buyerName), WebUtility.HtmlEncode(eventName)]}
                {refund}
                {donation}
                """;
            return new EmailMessage(
                buyerEmail, buyerName, buyerUserId,
                localizer["Tickets_Cancel_Email_Subject", eventName],
                body, "ticket_event_cancelled", MessageCategory.System, Culture: culture, Urgent: true);
        }
    }

    /// <summary>
    /// The order ended without payment: <paramref name="failed"/> when the payment was declined, otherwise the hold
    /// lapsed. A payment that still lands later issues the tickets anyway, so the mail never says nothing was charged.
    /// </summary>
    public EmailMessage PaymentEnded(
        Guid buyerUserId, string buyerEmail, string buyerName, string eventName, string reference, bool failed, Uri buyUrl,
        Guid? deliveryId, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var kind = failed ? "Failed" : "Lapsed";
            var body = $"""
                <p>{localizer[$"Tickets_Email_Payment{kind}_Intro", WebUtility.HtmlEncode(buyerName), WebUtility.HtmlEncode(reference), WebUtility.HtmlEncode(eventName)]}</p>
                <p>{localizer["Tickets_Email_PaymentEnded_Late"].Value}</p>
                <p><a href="{WebUtility.HtmlEncode(buyUrl.ToString())}">{localizer["Tickets_Email_PaymentEnded_Retry"].Value}</a></p>
                """;
            return new EmailMessage(
                buyerEmail, buyerName, buyerUserId,
                localizer[$"Tickets_Email_Payment{kind}_Subject", eventName],
                body, "ticket_payment_ended", MessageCategory.System, Culture: culture, DeliveryId: deliveryId);
        }
    }

    /// <summary>The holder's ticket in resale sold; the refund follows in the evening batch.</summary>
    public EmailMessage ResaleSold(
        Guid holderUserId, string holderEmail, string holderName, string eventName, long refundMinor, Uri ticketsUrl,
        Guid? deliveryId, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var body = $"""
                <p>{localizer["Tickets_Email_ResaleSold_Intro", WebUtility.HtmlEncode(holderName), WebUtility.HtmlEncode(eventName)]}</p>
                <p>{localizer["Tickets_Email_ResaleSold_Refund", Money(refundMinor)]}</p>
                <p><a href="{WebUtility.HtmlEncode(ticketsUrl.ToString())}">{localizer["Tickets_Email_Resale_Open"].Value}</a></p>
                """;
            return new EmailMessage(
                holderEmail, holderName, holderUserId,
                localizer["Tickets_Email_ResaleSold_Subject", eventName],
                body, "ticket_resale_sold", MessageCategory.System, Culture: culture, DeliveryId: deliveryId);
        }
    }

    /// <summary>Sales closed with the holder's ticket still in the queue: no refund, and the ticket still admits them.</summary>
    public EmailMessage ResaleUnsold(
        Guid holderUserId, string holderEmail, string holderName, string eventName, Uri ticketsUrl,
        Guid? deliveryId, string? culture = null)
    {
        using (new CultureScope(culture, logger))
        {
            var body = $"""
                <p>{localizer["Tickets_Email_ResaleUnsold_Intro", WebUtility.HtmlEncode(holderName), WebUtility.HtmlEncode(eventName)]}</p>
                <p>{localizer["Tickets_Email_ResaleUnsold_NoRefund"].Value}</p>
                <p><a href="{WebUtility.HtmlEncode(ticketsUrl.ToString())}">{localizer["Tickets_Email_Resale_Open"].Value}</a></p>
                """;
            return new EmailMessage(
                holderEmail, holderName, holderUserId,
                localizer["Tickets_Email_ResaleUnsold_Subject", eventName],
                body, "ticket_resale_unsold", MessageCategory.System, Culture: culture, DeliveryId: deliveryId);
        }
    }

    private static string Money(long minor) =>
        WebUtility.HtmlEncode((minor / 100m).ToString("N2", CultureInfo.CurrentCulture) + " €");
}

/// <summary>One order with an open chargeback; <paramref name="Tickets"/> reads "barcode (kind, state)".</summary>
internal sealed record ChargebackMail(
    Guid OrderId,
    string Reference,
    string EventName,
    string BuyerName,
    string BuyerEmail,
    long ChargedBackMinor,
    string Currency,
    IReadOnlyList<string> Tickets);

/// <summary><paramref name="Tickets"/> starts with the holder's own ticket.</summary>
internal sealed record IssuedTicketMail(
    Guid? HolderUserId,
    string HolderEmail,
    string HolderName,
    string EventName,
    IReadOnlyList<TicketCard> Tickets,
    Uri MyTicketsUrl,
    string? BuyerName,
    Guid? DeliveryId);

/// <summary><paramref name="Kind"/> names a <c>Tickets_Delivery_Kind_*</c> key.</summary>
internal sealed record TicketCard(string HolderName, TicketHolderKind Kind, string Barcode, Uri CodeImageUrl)
{
    public NodaTime.Instant IssuedAt { get; init; }
}

internal sealed record OrderReceiptMail(
    Guid BuyerUserId,
    string BuyerEmail,
    string BuyerName,
    string EventName,
    string Reference,
    NodaTime.LocalDate PaidOn,
    string? PaymentMethod,
    IReadOnlyList<TicketCheckoutOrderLine> Lines,
    long TotalMinor,
    long RefundedMinor,
    Uri OrderUrl,
    Guid? DeliveryId);
