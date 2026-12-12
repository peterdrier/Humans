<!-- freshness:triggers
  src/Sections/Humans.Tickets/Views/**
  src/Sections/Humans.Tickets/Controllers/**
  src/Sections/Humans.Tickets/Services/**
  src/Sections/Humans.Tickets/Domain/TicketAttendee.cs
  src/Sections/Humans.Tickets/Domain/TicketOrder.cs
  src/Sections/Humans.Tickets/Domain/TicketSyncState.cs
  src/Sections/Humans.Budget/Domain/TicketingProjection.cs
  src/Sections/Humans.Tickets.Contracts/TicketConstants.cs
  src/Sections/Humans.Tickets/Data/Configurations/**
  src/Sections/Humans.TicketTailor/**
  src/Sections/Humans.Tickets/Contracts/ITicketVendorService.cs
-->
<!-- freshness:flag-on-change
  Ticket dashboard, sales/attendees/orders views, sync triggering, codes/redemption, and gate list. Review when ticket views, sync service, or ticket entities change.
-->

# Tickets

## What this section is for

The Tickets section sells event tickets and tracks who has one. An event either sells in Humans (`/Tickets/Buy`, paid on the payment platform's own page) or through an external vendor, whose orders, attendees and redeemed codes this section mirrors. Either way it matches tickets to humans so the ticketing team can report on sales and see who has not bought yet.

Ticket data syncs automatically. Attendees are auto-matched to humans by email, so if the email on the issued ticket matches a **verified** email on your profile, your ticket shows up on your home dashboard on its own.

## Key pages at a glance

- **Your Ticket card** — card on your home dashboard (`/`) showing your ticket status
- **Buy** (`/Tickets/Buy`) — buy tickets for yourself, your children and other people
- **My tickets** (`/Tickets/Buy/Mine`) — your tickets with QR codes, resale and companion requests
- **Tickets dashboard** (`/Tickets`) — summary cards, daily sales chart, fees by payment method, attention list, recent orders
- **Orders** (`/Tickets/Orders`) — paginated orders with donation/VAT columns
- **Attendees** (`/Tickets/Attendees`) — paginated attendees with VIP badges and taxable/donation split
- **Codes** (`/Tickets/Codes`) — discount-code redemption tied to campaigns (read-only here; codes are *generated* on the Campaign detail page)
- **Who Hasn't Bought** (`/Tickets/WhoHasntBought`) — active Volunteers without a valid ticket for the current event
- **Sales Aggregates** (`/Tickets/SalesAggregates`) — weekly, quarterly and monthly (accountant) reports

## As a Volunteer

### See whether you have a ticket

Your home dashboard (`/`) shows a Ticket Status card. If at least one valid attendee record is matched to you, it confirms you have a ticket and shows the count when you have more than one. If nothing is matched, it shows a buy button: to the Humans buy page (`/Tickets/Buy`) while an event is on sale in Humans, otherwise out to the vendor's purchase page (and a "Different email?" link to your profile emails). Tickets bought in Humans are listed with their QR codes at `/Tickets/Buy/Mine`, linked from the card. If ticketing is not configured at all, you see a warning instead, and if your ticket status can't be loaded the card says so rather than claiming you have no ticket. Between events, while the event is marked off season, the card is hidden.

For imported tickets, matching is by **attendee email**, not buyer email. The sync compares each attendee email against every **verified** email on every user, normalized so gmail/googlemail aliases collide. If you bought tickets for other people but not one for yourself, you do not count as having a ticket — buyer-only matches don't earn coverage.

![TODO: screenshot — Dashboard Ticket Status card in the "has ticket" state]

### Get your ticket matched

For a ticket bought in Humans, check the named holder and the payment status on your order. For a past imported ticket, check the event and the attendee email on the order. You can verify that address at `/Profile/Me/Emails`. If the order is still missing, contact the ticket team. The Dashboard ticket card links to where you can buy when you do not already have one matched.

### Buy a ticket

While an event sells in Humans, the ticket card on your home dashboard links to `/Tickets/Buy`. You need an account first, because every ticket carries its holder's legal name: if you are signed out, the page asks for your email and sends you a sign-in link, or starts signup if you are new.

The buy page lists each event on sale with your price. You can add children (pick a child ticket type for each), a VIP ticket (the ticket plus a donation) or a plain donation. Read the ticket rules on the page and tick that you accept them; you do this on every order. Then you go to the payment page, and come back to your order page (`/Tickets/Buy/Order/{id}`), which shows when it is paid. Your ticket email with its QR code follows, and your tickets are listed with their QR codes at `/Tickets/Buy/Mine`.

During early sales only invited members (for example asociados and colaboradores in an early wave) see an event on sale, at their early price. Everyone else sees it once general sale opens.

### Buy tickets for other people

On the buy page you can add other people by the email address they have verified in Humans. They must already be in Humans with a legal name; nobody gets an account made for them, so ask them to join first. Each gets an adult ticket in their own name, at the public price, and their own ticket email; you pay once. The page refuses an address that matches no account, your own address, or someone who already has a ticket, has one up for resale, or is on another unpaid order. Buying for others does not give you a ticket yourself.

### Resell a ticket you can't use

There is no refund on request: if you can't go, resell your ticket. On `/Tickets/Buy/Mine`, put your adult ticket up for resale. It joins the resale queue, oldest first, and the page shows your place. Child and companion tickets go with their adult ticket and are never resold alone. You can withdraw your offer at any time, except while a buyer is paying for it. While your offer is open your ticket does not admit you at the gate.

When resale opens, eligible purchases draw from the queue first. Some special prices use new stock while regular sales are open. If yours sells, you get an email and your ticket and linked tickets stop admitting you. If sales close without a sale and the event goes ahead, you get an email, your ticket admits you again and there’s no refund.

The evening run checks the payments once **at least 12 hours** have passed since the sale. If the checks pass, we request a refund of the ticket price to the original payment method. Donations are excluded. Payment problems can delay the request or require the ticketing team to review it. Your bank may take longer to credit the payment.

You can also email a resale link to a friend from the same page. Only that person, signed in with that address, can use the link, and only for themselves. Your offer stays in the public queue meanwhile, so whoever buys first gets your ticket; your friend then gets the next ticket in the queue at the same resale price.

### Ask for a companion ticket

If the event offers companion tickets and you hold a valid adult ticket, you can ask on `/Tickets/Buy/Mine` for a free companion ticket for someone already in Humans: give their verified Humans email and a short note on why. You can have one request waiting at a time and can withdraw it. The ticketing team approves or declines it. If approved, the companion gets their ticket by email and you get a zero receipt; if declined, you see the team's note on your ticket.

## As a Board member / Admin (Tickets Admin)

Tickets Admin, Admin, and Board all see the Tickets dashboard, the attendee-contacts preview, and the gate-account page. Board can view everything but cannot trigger sync, export, generate codes, apply the contact import, or set the gate password — those require Tickets Admin or Admin.

### Dashboard, orders, and attendees

`/Tickets` shows five summary cards across the top — Tickets Sold (with a break-even progress bar against capacity), Gross Revenue (with a fees percentage), Net Revenue (with the Stripe / TT split, plus Stripe's VAT on its fees and any withheld tax), Avg. Gross Price, and Tickets Remaining. Below them are a Daily Sales chart with a 7-day rolling average line, a Fees by Payment Method table when fees are present, an Attention list (unmatched orders, sync errors, low-remaining warning, and a link to "Who Hasn't Bought?"), and Recent Orders.

`/Tickets/Orders` lists every order with search, sort, filter (payment status, ticket type, matched/unmatched), and per-order donation, VAT, discount, payment-method, and Stripe-fee columns. `/Tickets/Attendees` lists every issued ticket with a VIP badge above the VIP threshold (315 EUR) and the split between taxable portion and VIP donation premium; its search box matches attendee name, email, or the ticket's barcode.

![TODO: screenshot — `/Tickets/Orders` with the paginated order list, donation and VAT columns]

### Look up a ticket at the gate

The Scanner section's ticket lookup (`/Scanner/Tickets`) uses your device camera to scan a ticket's barcode and shows the holder, ticket type, and status — and, for a voided ticket, who it was transferred to and when. Only the current event's tickets match; an older barcode reads as not found. When the ticket is matched to a member, the card also shows their early-entry date and how they earned it, whether they have already checked in this event, any required consents they have not signed, and what they have committed to provide — shifts and the events they submitted. It is read-only — it never checks anyone in.

The gate laptop signs in with a shared, admin-free account and lands on the Gate terminal (`/Gate`), not on this lookup. Tickets Admin and Admin set or rotate its password at `/Tickets/Admin/Gate`; the laptop then signs in at `/Account/GateSignIn`. Rotating the password signs out any existing gate sessions within half an hour.

### Trigger a sync

Sync runs on a schedule (every 5 minutes in the shipped configuration) while **Scheduled sync** is switched on under the Tickets tab of `/Settings` (off by default; turn it off once sales have ended). Tickets Admins and Admins can also trigger one manually with the **Sync Now** button at the bottom of the dashboard, whether or not the schedule is on. A sync pulls new and updated orders, attendees, and gate check-ins from the vendor since the last successful sync (using `LastSyncAt` as the cursor), upserts them, re-runs email matching, enriches paid orders with Stripe fee data when a payment-intent id is present, recomputes VAT using the VIP split, marks used vendor codes as redeemed on their campaign grants, and reconciles `EventParticipation` rows for matched users.

A separate **Full Re-sync** button (Admin-only, with a confirmation prompt) clears the cursor and re-fetches every order from the vendor. Use this only when you suspect the incremental sync has missed historical data.

### Codes and sales reports

`/Tickets/Codes` shows which discount codes have been used and ties them back to their campaigns. Code *generation* happens in the Campaigns section — open the relevant campaign at `/Campaigns/Admin/{id}` and use the generate-codes action there (Tickets Admin or Admin only). Board can view this page and the redemption table but cannot generate codes.

`/Tickets/SalesAggregates` gives weekly (Monday–Sunday) and quarterly (calendar Q1–Q4, matching the Spanish tax convention) views of revenue, Donations, VIP Donations, VAT, and Net. Figures come from the VIP split logic, not the vendor's own tax line items. A Monthly Income for Accountant card buckets income by purchase month (Europe/Madrid) and has an **Export CSV** button for Tickets Admin and Admin; Admin alone also gets a **Ticketing Donations** button that downloads the donor list for the accountant (one row per VIP-ticket premium or separate donation on a paid order, with the buyer's name and email; every download is audited). A By Ticket Type card breaks down tickets sold and face value (the listed price, before discounts and donations) per ticket type. A Discount Codes by Campaign card shows codes granted, codes used, and the average and total discount per campaign, with codes that match no campaign grant grouped as vendor codes. All money columns are EUR — the currency is named in the column header rather than repeated in each cell, so the tables paste cleanly into a spreadsheet.

### Who hasn't bought yet

`/Tickets/WhoHasntBought` lists active Volunteers with no valid ticket for the current event (buying for someone else, a voided ticket or a ticket from an earlier year does not count), excluding those who have declared they are not attending this year. Filter by team, membership tier, or ticket-status, and search across name and any verified email (so you can find humans whose ticket was bought under a secondary address).

### Backfilling participation

When you import historical attendance from outside the vendor (e.g. from a previous year's spreadsheet), Admins can paste a CSV of `UserId,Status` rows at `/Tickets/Participation/Backfill`. The page is scoped to the active event year. Tickets Admin and Board do not have access to this page.

### Import attendee contacts

`/Tickets/Admin/Contacts` lets you provision Humans accounts for ticket attendees who aren't matched to a human yet — useful for getting buyers into the system. Preview the import first, then apply it (Tickets Admin and Admin; Board sees the preview only).

### Sync configuration

Vendor `EventId`, sync interval, and break-even target live in `appsettings`'s `TicketVendor` section; the API key comes from the `TICKET_VENDOR_API_KEY` environment variable. None of these are editable from inside the app — they're set at deploy time. The Tickets tab of `/Settings` (Tickets Admin and Admin) holds the in-app settings: the scheduled-sync switch, and the post-event hold, how many days after an event a ticket holder's account deletion waits before the event's personal data is erased at its ticketing platform. Stripe enrichment requires `STRIPE_TICKETS_KEY` to be set; if it's missing, fee columns stay empty but everything else still syncs.

## Related sections

- [Profiles](Profiles.md) — tickets match by verified email addresses, and the ticketing notification category is locked on when you have a matched ticket
