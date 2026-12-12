<!-- freshness:triggers
  src/Sections/Humans.Finance/**
  src/Sections/Humans.Holded/Contracts/IHoldedService.cs
  src/Sections/Humans.Holded/Services/Service.cs
-->
<!-- freshness:flag-on-change
  Ledger coverage, account conventions, statement presentation and the Spanish reporting basis.
-->

# Financial statements

[Finance](../Finance.md#routing) reads posted Holded entries. The reports share the journal, signs and period. They have no write path, external calls, stored copies, tax estimates or submission action.

## Use Cases

### Review the books as a Board member

Open **Finance → Statements**. **YTD** shows 1 January through the latest Holded sweep this year. Reloading picks up the latest successful sweep. If the last sweep was in a previous year, YTD explains the gap. A balance sheet uses the end date. Movements include both local calendar days.

Choose a year to see January through December immediately, keeping the statement and presentation. The switch lists earlier years with postings and a sweep covering 31 December, newest first. It skips missing years. Confirm the opening, close and completeness before using the figures.

Choose a statement or presentation to open it for the same period. **Custom dates** reveals **From** and **Through**. When both dates are valid and in order, the figures and the URL update in place. Incomplete or reversed dates leave the last report visible. With scripting off, use **Apply dates**.

A period preset (`period=ytd` or a four-digit year) takes precedence over earlier dates. Links with dates only still open the custom view.

The comparison shifts both endpoints back one year, clamping leap day. Earlier postings must exist for that comparison. Expand a row to compare each account or cash entry with its source. Compare the balance sheet's assets with liabilities plus net assets and the closing cash and funds with their movement statements.

### Trace the period result as treasurer

Check posting dates, signed expenses, refunds and recharges. Expand product contributions to trace sales and pooled costs. Resolve missing matches in the books before drawing conclusions. For expected dates and planned VAT use **Cash forecast**. That separate view follows the active budget. Its ticket runway starts with paid ticket revenue and consumes scheduled expenses.

### Review a draft for Spain

Choose **España** in any UI language. Review **Balance**, **Cuenta de resultados** including net asset changes, and **Memoria**. The latter supplies ledger extracts and a cash reconciliation alongside outstanding disclosures. A period shorter or longer than one calendar year is flagged. Check comparisons, document classifications and complete the applicable notes outside Humans. Neither presentation certifies the books.

### Investigate incomplete figures

A missing sweep, empty journal, period beyond the sweep, inconsistent account read or sweep change blocks totals. Overdue sync (36 hours), unbalanced entries, missing accounts, chart discrepancies and ambiguous movements identify affected figures. Review the whole-ledger versus chart differences separately from the period. Holded may exclude unconfirmed entries from its chart. A dash means unavailable. A numeric zero with no warning is the sum of the available postings.

## Read and reconciliation rules

- `FinanceOverviewService` uses `IHoldedService` to enumerate raw account totals, read each posted account including zero-net, archived and chartless accounts, and check the returned lines. The ledger timestamp is the beginning of a successful sweep. A same-day view is provisional. The usual 45-day refresh, cold historical pull and targeted balance repairs do not prove complete history. The mirror keys on journal number and line, without year. Confirm number reuse, deleted or backdated lines, late reversals, unconfirmed entries and the opening trial balance against Holded. Books began in 2026. A prior year cannot be reconstructed from today's balances.
- `StatementLedger` groups by organisation day and entry number. Credit less debit is positive for income, liabilities and funds. Reverse the sign for assets and cash. Reversals take effect when posted. A balanced 1 January opening replaces the carried book before other postings that day. A labelled 31 December balance-sheet close stays out of the figures even if incomplete. Check individual differences against the pre-close book, including unconfirmed postings and split entries.
- The year-end checks recognise whole labels including `Cierre del ejercicio 2026` and `Asiento de apertura ejercicio 2027`. A description such as `Cierre de caja` still records ordinary activity. An unlabelled exact reversal or repetition of the full book including equity at the year boundary requires confirmation. Before a year's first posting, a balance can carry forward with a warning only when the mirror contains entries in that year and the preceding year. A wholly missing year blocks the period. Without opening history, opening and movement reconciliation are unknown and accumulated balances are provisional.
- Result transfers between 6/7 and 129 and direct equity transfers between 8/9 and 13 change the book but add no activity. Unclosed nominal balances plus 129 contribute to net assets once. A reserve allocation between 12 and 11 changes both components without changing their sum. Check the allocation of any prior-year result still on 129.
- `StatementRows` groups 2 as long-term assets, 3 as inventory, 4 by receivable, payable and tax nature, and 5 by cash, investment or debt. Contra accounts reduce their class. Review opposite balances, maturities, restrictions, group relationships and suspense. Unmapped balances appear in the checks outside classified totals. Unmapped nominal postings remain in the result. VAT 472/477 stays on the balance sheet. Ticket and donation reclassifications use the posted 721/747 amounts.
- `StatementCash` uses 570–576 including the Pleo wallet. Stripe 441 stays receivable until settlement. Bank transfers cancel. Trade and payroll settlements, interest, dividends received and income tax are operating. Fixed asset and investment settlements are investing. Borrowing, repayments, fund contributions and capital grant receipts are financing. Shared journals split only when counterpart signs and classes support it. Ambiguous net cash remains in the reconciliation outside the three classes. Verify restricted cash, deposits, FX, card settlement fees and asset purchases paid through ordinary supplier accounts. Noncash entries do not create receipts or payments.

For equipment bought on credit, trace the supplier account back to its last zero balance. When the outstanding balance consists solely of fixed assets (20–23) and any input VAT, direct bank payments against it count as investing, including instalments in later periods. The invoice creates no cash flow. Its payable and VAT stay out of operating working capital. An unchanged opening preserves the classification. A mixed balance or changed opening requires review. Ordinary payments then remain provisionally operating and the warning links to the purchase and account. The mirror has no invoice-to-payment key. Equal amounts alone cannot identify the invoice.

Direct cash posted to 747/748 follows the operating donation and grant convention. Confirm the use of funds with the treasurer, especially whether a receipt belongs in financing under Note 30, item 9c. Releases through 842 do not create cash. Direct 669/769 payments and receipts are other operating flows unless identified separately as interest. Finance charges and income accrued against trade accounts already affect working capital. Note 30 avoids a second adjustment, keeps exchange differences on settled trade balances in the payment and separates currency effects on cash. Adjustments trace back to the individual entry.

## 2026 product reconciliation

The historical map comes from the treasurer's 2026 P&L specification in `nobodies-finance` and the later Barrio services account list. Current Store settings describe today's products. They cannot reconstruct historical shared purchases. Use this breakdown only within 2026. A missing cost or a cost account with no period postings leaves contribution unknown. No allocation of ticket fees, shared overhead or tax is inferred.

The income column below uses the suffix of 759000xx, recharges use 629900xx and costs use 629001xx. A recharge credits expense and offsets a department debit. The breakdown never adds a second income or expense to the statement.

| Product | Income | Recharge | Cost |
|---|---|---|---|
| Tickets | 72100001 | — | — |
| Buses | 01 | — | 30 |
| Ice | 02 | 09 | 34 |
| Water | 03 | 10 | — |
| Containers | 04 + 05 | 08 | 33 once |
| Power | 06 | 01 | 24 + 17 |
| Cabins | 07 | 07 | 32 |
| Gas | 08 | 06 | 31 |
| Fire extinguishers | 09 | 04 | 23 |
| Pallets | 10 | 11 | 42 |
| Skips | 11 | 03 | — |
| Augers | 12 | 05 | — |
| Earth rods | 13 | 02 | — |
| Water cubes | 14 | 12 | 43 |
| Storage | 15 | — | — |
| Package delivery | 16 | 13 | 44 |

## España reporting basis

The [association's statutes](https://nobodies.team/estatutos.html) describe a cultural asociación and a calendar year, with accounts submitted to the General Assembly. Confirm the registered statutes, governing jurisdiction and any declaration of public utility. The mandatory state scope includes public-utility associations and foundations under state competence. The association's legal form alone does not establish that status. Check other applicable rules and any additional activity report with the adviser. See [ICAC on scope](https://www.icac.gob.es/node/416) and [consolidated RD 1491/2011](https://www.boe.es/buscar/act.php?id=BOE-A-2011-18458).

The [normal ESFL plan, part III](https://www.boe.es/buscar/act.php?id=BOE-A-2013-3781) is the reference presentation. This is a condensed working draft. No eligibility choice is automated. Use the consolidated decree above for thresholds and the [separate PYME plan](https://www.boe.es/buscar/act.php?id=BOE-A-2013-3736) where applicable. Review two of three ceilings, the two-year transition, first-year rules, group aggregation, exclusions and prior elections. Income here combines own-activity income with net commercial turnover. Headcount means average employees.

| Test | Assets | Annual income | Employees |
|---|---:|---:|---:|
| Abridged balance and notes, or PYME size test | €4m | €8m | 50 |
| Abridged income statement | €11.4m | €22.8m | 250 |
| Optional microentity criteria within PYME | €150k | €150k | 5 |

The normal notes include the cash flow statement in note 30. Check relief for abbreviated accounts or PYME separately. The draft compares observed operating cash with the pre-tax result, identifiable noncash adjustments, working capital and separately identifiable interest, dividends and tax. Explain the residual and complete the investment and financing detail. Confirm own versus commercial activity, grants and restrictions, reserves, interrupted operations, policy changes and corrections. Notes 3, 11–13 and 16 provide selected balances only. Still needed are the surplus proposal, accounting policies, activity and beneficiary data, related parties, commitments, tax and other applicable disclosures, including subsequent events.
