# Monthly reality check

The first Saturday of each month, the [maintenance dispatcher](dispatcher.md) runs this instead of Drift radar. It checks facts that go stale with time and the outside world, which no code diff reveals. Quarterly items join it on the first Saturday of Jan, Apr, Jul and Oct. Anyone can also run it by hand: "follow docs/maintenance/reality-check.md".

## Posture

- **Fix text, ask about the rest.** Wrong or dated wording gets fixed in one PR, `reality-check/YYYY-MM-DD`. Anything that needs Peter (a decision, a prod credential, a legal fact) becomes one issue labeled `question` ([`questions-for-peter`](../../memory/process/questions-for-peter.md)), written to stand alone.
- **Never guess a fact.** If you can't verify a claim from the repo, a public source or the read access this run has, file it as a question.
- **Unattended-safe** ([`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md)): stay inside the checkout, never wait on a prompt. Never edit Peter's two rules files.
- **Prod-only checks** use whatever read access the run has (e.g. the Humans MCP server's logs tool). With none, file the check as a question.

## Steps

1. **Backpressure check.** If a PR branch starting `reality-check/` is open, stop: report its link in one line and exit. Nothing is queued.
2. **Monthly checks.** Branch `reality-check/YYYY-MM-DD` off `origin/main`, then work through:
   - **Dated claims.** Seasonal or dated wording in `src/Humans.Base/Models/SectionHelpContent.cs` and `src/Sections/*/Docs/help/**` ("for 2026", past sale windows, past events). Rewrite or remove what is past.
   - **Tour page stats.** `src/Sections/Humans.Tour/Views/Tour/Index.cshtml` ("2000+ humans", "50+ sections"). Compare with prod user count (or file a question) and `ls src/Sections`.
   - **README "Selected Milestones".** Add the month just finished: merged PRs and shipped features since the last entry.
   - **About page contributors.** `src/Humans.Web/Views/About/Index.cshtml`: names still match the contributors on the repos.
   - **Screenshot placeholders.** Count `TODO: screenshot` in `docs/guide/`; fill what the app can now show, following [`docs/architecture/screenshot-maintenance.md`](../architecture/screenshot-maintenance.md).
   - **Background-job health.** Failed Hangfire/Cron runs in the last 30 days; provider syncs whose keys can expire (Holded, Pleo, Stripe, TicketTailor, Google, SEPA); the GitHub token that syncs legal documents from nobodies-collective/legal; `MailerLite:AudienceSyncCron` unset (is that still intended?). Each failure or expiring key is a `question` issue naming the job, the error and the date.
3. **Quarterly checks** (first Saturday of Jan, Apr, Jul, Oct only):
   - **GDPR audit.** Every personal-data field has an export contributor, a deletion path and consent where it applies; no PII in log templates; the Privacy page's "up to 7 years" retention claim, which no job enforces (state in the PR or a question whether it is still true).
   - **Migration squash check.** Per the log's current row: compare `/Debug/DbVersion` on prod, QA and local dev. The oldest `lastApplied` is the safe squash boundary. Report it; never squash unasked.
   - **Privacy and legal facts.** NIF, address, DPO contact on the Privacy and legal pages against the association's current registration.
   - **Accessibility statement.** Review date in `src/Humans.Web/Views/About/Accessibility.cshtml`: re-review and bump it, or ask.
   - **IBAN registry.** Copy in `src/Humans.Base/Helpers/IbanValidator.cs` against the current SWIFT IBAN registry (new countries, changed lengths).
4. **Open one PR** to `origin/main`, titled `docs: reality check YYYY-MM-DD`, listing what was fixed, and add the `question` label if any item needs Peter. If nothing changed, open no PR; still file the questions.
5. **Tend it** until CI is green, under the normal steward rules.
6. **Update your row** in `docs/architecture/maintenance-log.md` (Last Run, Next Due, one-line note), in the PR when there is one.
7. **Report** in at most 5 lines: the PR link, the issues filed, and what could not be verified.
