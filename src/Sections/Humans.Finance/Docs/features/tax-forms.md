<!-- freshness:triggers
  src/Sections/Humans.Finance/**
  src/Sections/Humans.Holded/Contracts/**
-->
<!-- freshness:flag-on-change
  Tax comparison sources, cutoff, account treatment, AEAT box hints and limitations.
-->

# Spanish tax comparisons

[Finance](../Finance.md) → Tax calendar → Compare Spanish tax forms. The calendar estimates what comes due next. This worksheet reconstructs a selected quarter using all legs of each journal entry. The two can differ, especially on mixed bank entries, rent and unpaid fees.

## Use Cases

### Compare a quarter with the accountant

As a FinanceAdmin, Admin or Board reader, I choose Q1–Q4 from 2026. The default is the last closed quarter. I copy amounts from the accountant’s 303 and 111 into the corresponding boxes. The difference is books minus accountant in EUR. I can check the accountant’s arithmetic even without a ledger. Blank means unknown. A zero difference tests an amount, never completeness or eligibility.

I expand a breakdown to trace dated, signed amounts to Holded accounts and entries, including movements left out. I check invoices, payment dates and quarter-end transfers before asking about unexplained differences. The only submitted fields are year and period. Entered amounts and arithmetic stay in the page, with no write, upload, storage or filing.

### Review a year

I choose Year to compare the sum of the quarterly returns covering the same dates. I can open a quarter to investigate. An open year covers only dates through the last sweep. A missing quarter within the covered dates leaves affected aggregates blank. Annual checks support the accountant’s [390](<https://sede.agenciatributaria.gob.es/Sede/ayuda/manuales-videos-folletos/manuales-practicos/manual-iva-2026/capitulo-09-declaraciones-informativas-iva-379/declaracion-resumen-anual-modelo-390/contenido-modelo-390.html>) and [190](<https://sede.agenciatributaria.gob.es/Sede/ayuda/manuales-videos-folletos/manuales-practicos/folleto-actividades-economicas/7-otras-obligaciones-fiscales-retenciones/7_2-retenciones-ingresos-cuenta-rendimientos.html>) review. The accountant still needs VAT registers, annual adjustments, recipient records and exempt payments, and confirms the filing obligations.

## What the comparison measures

The reference is the AEAT [2026 VAT instructions](<https://sede.agenciatributaria.gob.es/Sede/todas-gestiones/impuestos-tasas/iva/modelo-303-iva-autoliquidacion_/instrucciones-2026.html>) and the association’s 2026 journal conventions. Confirm mappings before relying on a later exercise. All box hints are candidates.

| Model and boxes | Journal control | What to verify |
|---|---|---|
| [303](<https://sede.agenciatributaria.gob.es/Sede/todas-gestiones/impuestos-tasas/iva/modelo-303-iva-autoliquidacion_/instrucciones-2026/instrucciones-02-12-2t-4t-2026.html>) · 27 | 477 credits less debits. A single positive sale base matching one rounded rate suggests 01/03 (4%), 04/06 (10%) or 07/09 (21%). | Check rates, taxable base and both signs of corrections (14/15). Zero-rated, exempt and information-only operations may have no VAT leg. |
| 303 · 45 | 472 debits less credits, before deduction checks. Single purchase bases suggest 28/29 or 30/31. | Check invoice eligibility and receipt period, late invoices, prorrata, imports (32–35), capital goods, adjustments and corrections (40/41). |
| 303 · 46 | Output less input on the books, compared with return 27 less 45. | Check prior credits 110 less 78 equals 87, excluding new credits. Confirm allocation, deferred imports, rectifications and other adjustments separately before comparing 69 and 71. |
| [111](<https://sede.agenciatributaria.gob.es/Sede/todas-gestiones/impuestos-tasas/pagos-cuenta/modelo-111-reten_____moniales-imputaciones-renta-autoliquidacion_/instrucciones.html>) · 28 | 4751 credits with bank payment and 640 payroll or 623 fees suggest 02/03 or 08/09. Pure 4751 payments via bank are excluded. | Verify actual payment period, recipients (01/07), taxable gross, in-kind payments and other categories. Accruals, corrections and unresolved entries block this total. Check 621 rent separately for [115](<https://sede.agenciatributaria.gob.es/Sede/procedimientos/GH02.shtml>). Compare 28 less any previous result in 29 with 30. |

- For 2026 gross tickets (72100001) and buses (75900001), only booked 477 enters the control. Sales without any related 477 line that month trigger a warning. A posting cannot prove a complete split. Check the monthly 10% split against ticket income excluding donations (747) and bus records. Tickets admins can supply the monthly accountant export. Rounding prevents recovering an exact base by dividing tax by the rate. Gross receipts and Stripe payouts do not add VAT again.
- Paired 472 and 477 legs remain on both sides. Check EU service fees such as Stripe against invoice country and VAT ID, then 10/11 and, if deductible, 36/37. Other reverse charges may require 12/13 and domestic input boxes. Verify asset purchases separately. The [349](<https://sede.agenciatributaria.gob.es/Sede/ayuda/manuales-videos-folletos/manuales-practicos/manual-iva-2026/capitulo-09-declaraciones-informativas-iva-379/declaracion-recapitulativa-operac-intracomunitarias-modelo-349/contenido-modelo-349.html>) needs operator IDs, transaction keys, separate bases and corrections. A paired entry cannot establish EU status.
- Exclude VAT-only transfers to 4700 or 4750 and marked balance-sheet opening and closing entries on 1 January and 31 December. Recognised labels include “Asiento de apertura del ejercicio” and “Asiento de cierre del ejercicio” with or without the year.
- Expand **Unresolved VAT** to inspect direct bank payments or refunds, mixed settlements, ambiguous VAT-only pairs and unmarked balance-sheet VAT entries on the opening or closing date. These leave that quarter’s 303 and the corresponding year totals blank. The worksheet assesses 111 separately.
- A net debit to 477 or credit to 472 can be a settlement through a creditor or suspense account. Without a corresponding debit to group 7 or credit to group 6 or accounts 20–23, the worksheet flags the reduction for review. Check the original invoice, credit note or payment record before treating it as an adjustment.

## Coverage and limits

Finance reads the local Holded mirror through `IHoldedService`. It includes zero-net, archived and chartless postings and groups by Madrid date and journal number. Missing legs, conflicting identifiers and duplicate lines block affected totals. A changed sweep or inconsistent account sums interrupt the comparison. Chart differences and sweeps older than 36 hours need review. An unswept or uncovered period has no estimate. A successful trailing sweep alone cannot prove full history. Confirm older amendments with a full sync and the registers.

The journal lacks invoice tax codes, evidence of deductible shares and complete payment and recipient history. The purchase mirror’s present balance cannot reconstruct earlier payments. This page does not determine the entity’s tax regime, prepare a corporate income tax return, reproduce every box or submit declarations.
