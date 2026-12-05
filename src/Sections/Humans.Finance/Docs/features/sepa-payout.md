<!-- freshness:triggers
  src/Sections/Humans.Finance/**
  src/Sections/Humans.Finance.Contracts/**
-->
<!-- freshness:flag-on-change
  Treasurer payout review, bank upload, booking, recovery and cancellation journeys.
-->

# SEPA payout of creditor balances

Treasurers pay member creditor balances through Banco Sabadell, then account for the money in Holded. Generating a bank file does not itself settle a balance. [Finance.md](../Finance.md) owns configuration, payability, file format, matching, posting, recovery, authorization and retention rules. The [expense reimbursement process](../expense-reimbursement-process.md) describes the wider journey from an expense claim to settled books.

## Use Cases

### Review and generate a payout

As a FinanceAdmin or Admin, I select payable accounts on Creditors, adjust their payment amounts and the per-transfer cap, then review the proposed batch before generating it. I can make a partial payout and leave the remainder owed. Refused accounts show a reason so I can resolve the problem before trying again.

After confirmation I download the XML file and upload it through Sabadell's **Enviar ficheros**. The saved file and its transfer rows let me identify that batch later; recipients receive the payout announcement in their language. Real bank upload remains a manual operator step.

### Book transfers paid by separate bank lines

As a treasurer, I open SEPA payouts after the outgoing bank lines reach the Holded mirror. A text-matched transfer can be booked from its row; amount-and-date matches require whole-file approval through **Book file**. If the bank executed the file late, I adjust the date tolerance and review the new matches before approving them.

Booking starts in the background. I can leave the page and return to see its progress and outcome without stopping a half-posted payment. Ambiguous or unbookable matches explain why they need investigation instead of offering a booking button.

### Process a file paid by one bank line

As a treasurer, I use **Process** when Sabadell debits a whole file as one line. I review that file's candidate line before approving it, so each recipient's payment is accounted for against the shared bank debit.

### Recover a partially completed booking

As a treasurer, I inspect the booking outcome and audit trail after a Holded failure, then retry an eligible unfinished booking. The page distinguishes partial booking from a completed booking still awaiting reconciliation. When references cannot be confirmed, a journal remainder needs matching, or the transfer is too old for automatic matching, I finish the work in Holded as directed.

The scheduled sweep handles eligible text matches and reconciliation rechecks; amount-only approvals and whole-file processing remain deliberate human actions.

### Withdraw a bank-cancelled transfer

As a treasurer, I use **Withdraw** after the bank cancels an unexecuted transfer. The retained row records who withdrew it and when, the member receives a cancellation message, and the account becomes eligible for a replacement payout.

### Cancel a rejected file

As a treasurer, I use **Cancel file** after the bank rejects the whole file, provided none of its live transfers has progressed beyond withdrawal eligibility. I can then prepare a replacement file from Creditors. Cancellation retains the original record and sends no separate member email.

### Inspect payout records

As a Board member, I read the creditor and payout pages and audit trail to understand what was generated, booked or cancelled, without making changes.

As a recipient, I receive payout and individual-withdrawal messages and can obtain my retained payout history through the GDPR export.
