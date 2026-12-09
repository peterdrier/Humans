<!-- freshness:triggers
  src/Sections/Humans.Store/**
  src/Sections/Humans.Stripe/**
-->
<!-- freshness:flag-on-change
  Store catalog editing, order lifecycle, ordering deadline gate, invoice issuance, Stripe checkout, and resource-based authorization — review when Store services/entities/controllers/auth handlers change.
-->

# Store

## What this section is for

The Store is where camp leads order supplies and services for their camp — things like water, ice, and tokens — from a catalogue set up for each event year. Each order belongs to a specific camp's season and is paid by card through Stripe checkout (a bank debit mandate also works).

Store Admin and Finance Admin look after the catalogue, keep an eye on orders, and handle the money side.

## Key pages at a glance

- **Camp orders** (`/Store`) — browse this year's catalogue and manage your camp's orders
- **Order detail** (`/Store/Order/{id}`) — an order's items, balance, and payment status; pay by card from here
- **Catalogue** (`/Store/Admin/Catalog`) — create and manage products (Store Admin, Finance Admin, Admin; Board read-only)
- **Add / edit a product** (`/Store/Admin/Catalog/Edit`) — product form: name, description, price, VAT, optional deposit, ordering deadline, Holded income, cost and dept-transfer accounts (Store Admin, Finance Admin, Admin)
- **Map accounts** (`/Store/Admin/Catalog/Accounts`): set the Holded accounts for every product of a year on one page (Store Admin, Finance Admin, Admin)
- **Summary report** (`/Store/Admin/Summary`) — totals by camp and by product for a year (Store Admin, Finance Admin, Admin; Board read-only)
- **Stripe payments** (`/Store/Admin/Payments`) — reconcile card payments against the ledger and record any that weren't picked up automatically (Store Admin, Finance Admin, Admin; Board read-only)
- **Team transfers** (`/Store/Admin/Transfers`): book department orders into Holded as internal transfers, month by month (Store Admin, Finance Admin, Admin; Board read-only)
- **Order years** (`/Store/Admin/OrderYears`) — give legacy orders with no recorded year their year, resolved from their camp season (Store Admin, Finance Admin, Admin; Board read-only)
- **Payment methods** (`/Store/Admin/PaymentMethods`) — fill in the method name on older payment rows that lack it (Store Admin, Finance Admin, Admin; Board read-only)

## Ordering for your camp (camp leads)

### Browse and start an order

Go to `/Store` to see what's available for your camp this year. Prices are shown VAT-inclusive as the headline amount, with the net price and VAT rate underneath. Start a new order and add items for what you need. While your order is still open it tracks the current catalogue price, so if a price changes the order updates to match; once an invoice is issued the prices are frozen as shown at that point. (Your order page lists any catalogue price changes that have happened since you started it.)

Each camp season has a single order.

People with the **Order for the team** permission on a department (a top-level team) can order for their department from the same page, one order per department per year. Department orders are non-billable: there is no Pay button, billing details or invoice.

### Add and remove items

You can add or remove items while your order is still **open** and the product's **ordering deadline** hasn't passed. Deadlines are set per product, so check each one — once a product's deadline is past you can't add more of it, even if your order is otherwise still open.

### Billing details

While your order is open, you can fill in the billing details (name, VAT ID, address, country, email) used if an invoice is issued.

### Pay

From your order's detail page, use **Pay** to pay by card — the payment is recorded automatically once it goes through. If a payment is already awaiting clearance (e.g. a bank debit mandate that hasn't settled yet), the Pay button is hidden until that payment either confirms or fails; this prevents a double charge. Pressing Pay again for the same amount takes you back to the same Stripe page; paying a different amount closes the earlier page and opens a new one. If you pay by bank transfer instead, a Finance Admin records it against your order by hand; there is no automatic matching from the org's accounts yet.

![TODO: screenshot — order detail page showing items, balance, and the Pay button]

## As a Board member / Admin (Store Admin)

The tasks below need the **Store Admin**, **Finance Admin**, or **Admin** role. Board members can open the catalogue, summary, payments, order-years and payment-methods pages read-only, but can't change anything. Within the Store, a Store Admin can do everything a Finance Admin can. All of these pages are reached from the Store section of the admin sidebar.

### Manage the catalogue

Go to `/Store/Admin/Catalog` to see all products, and add or edit one at `/Store/Admin/Catalog/Edit`. Each product has a name, description, unit price (EUR), VAT rate, an optional per-unit deposit, an ordering deadline, and an active/inactive switch. The product form shows both an ex-VAT and an incl-VAT price field — enter either and the other updates automatically. Each product also carries Holded accounts, each picked from a searchable list of the org's chart: the **income account** your accountant issued for that item, so its sales land in their own line in the books and you can read per-item break-even straight off the ledger; the **cost account**; and the **dept transfers** account that department orders are booked against. An item without an income account can't be invoiced, and one without a dept transfers account isn't booked for departments. The catalogue list shows ✓ when a product has all three, else "missing"; **Map accounts** sets them for the whole year's catalogue on one page. Switching a product off hides it from new orders without touching orders that already include it. Products belong to a year — the current event year decides which catalogue is live.

### Summary report

`/Store/Admin/Summary` totals up orders by camp and by product for a chosen year, including a camps-by-products grid.

### Stripe payments

`/Store/Admin/Payments` reconciles card payments taken through Stripe against what's recorded on orders. Card payments normally record themselves automatically, but if that automatic step isn't set up (or a payment slips through), this page lists every Stripe checkout and flags any paid one that hasn't been recorded yet. One click records all the missing ones — pulling the amount straight from Stripe, never re-typing it — and it's safe to run again any time. Payments recorded here but no longer found in Stripe are listed separately for you to look into; nothing is ever removed automatically. Sessions that are recorded but still awaiting settlement (e.g. a SEPA debit mandate that has been captured but hasn't cleared yet) are shown as **Recorded / Pending** — they are not counted toward the order balance until Stripe confirms the transfer.

### Issuing a camp's invoice

Open the camp's order and use **Issue invoice**. The button appears only on an open order with at least one item, and a new invoice can only be issued once the balance is exactly zero (until then a notice shows next to the button). It creates the document in Holded and approves
it in one step, then freezes the order — the prices stop tracking the catalogue and the order can
never be issued a second time.

Which document you get depends on the billing details on the order. With a name, an address and a
tax ID (a NIF, or a foreign camp's home-country tax number or passport number) you get a **full
factura**. Without them you get a **simplified invoice** — but only up to the legal ceiling; above
it you'll be asked to fill the details in first. Returned deposits are listed in the invoice notes;
any deposit the camp didn't get back is invoiced as income on the product's own line, at 21% VAT.

If an item is missing its Holded income account, nothing is sent to Holded and you're told exactly
what to fix. Once issued, the order's card and bank payments are booked onto the invoice in Holded
and Holded emails the invoice to the camp; a Finance Admin can retry the booking or resend the
invoice from the order page.

If an earlier attempt already left a document in Holded and its items or totals no longer match the order, issuing is refused and the order stays open.

> **Heads up:** the Finance order-review screen (entering manual payments by hand) isn't switched
> on yet.

### Deposit returns, refunds and payment corrections

On a camp's order page, Store admins can record a **deposit return** (credits a returned deposit to the order, up to the deposit still held) in any order state. **Refunds** — money you have already sent back from the Stripe dashboard — are recorded the same way but only by Finance Admin or Admin; they need a reference such as the Stripe refund id. Neither moves any money itself. Finance Admin or Admin can also record a **bank transfer** received (with the Holded bank movement id and its date), press **Check Stripe for refunds** to book refunds already issued on the Stripe dashboard, and **write off** a camp's shortfall before invoicing, with a reason. A negative balance means the org owes the camp. Only a full Admin can delete a payment row recorded in error, and an order holding any payment can't be deleted.

### Order years

`/Store/Admin/OrderYears` lists legacy orders left with no year recorded. Confirming the repair resolves each one's year from its camp season and saves it; rows whose camp season no longer exists stay listed but unchanged.

### Payment methods

`/Store/Admin/PaymentMethods` lists older payments whose method name isn't filled in yet; confirming the repair copies it onto each listed row.

## Related sections

- [Camps](Camps.md) — orders belong to a camp's season; camp-lead authority comes from Camps.
- [Budget](Budget.md) — the Store is part of the money side of the org.
