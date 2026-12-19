<!-- freshness:triggers
  src/Sections/Humans.Surveys/**
-->
<!-- freshness:flag-on-change
  Anonymity encoding (Identified/CompletionTracked/Anonymous), the no-completion-timestamp rule, server-side branching, idempotent invite ledger, and the no-cross-section-nav FK style — review when Survey service/entities/configs/controllers change.
-->

# Survey — Section Invariants

First-party, GDPR-compliant surveys: author typed/branching multi-language surveys, send tokenised email invitations to a resolved audience, collect responses across three anonymity tiers (invite link or public slug), and read results in-app, via CSV/JSON export, and a key-authed analysis API.

## Concepts

- A **Survey** is an authored questionnaire with per-culture title/intro/thank-you and optional invitation email subject/message (`LocalizedText`), a default culture, a status lifecycle (Draft → Open → Closed), an optional open/close window, an audience, and an optional public slug. It owns an ordered graph of questions.
- A **SurveyQuestion** is one ordered item on a page, typed (SingleChoice, MultiChoice, ShortText, LongText, Rating, Grid, Information, RankedChoice), optionally required, optionally gated by a **`ShowIf` branch condition**. Choice questions own ordered **SurveyQuestionOptions** (stable machine `Value` + `LocalizedText` label). Grid questions reuse those options as columns and store localized, stable-keyed rows directly on the question. Information items reuse Prompt as an optional heading and HelpText as sanitized Markdown, and may carry up to five labelled public images.
- A **branch condition** (`BranchCondition` + `BranchClause`, jsonb) is skip-logic: a question is visible only when its clauses (combined `All`/`Any`, operators `Is`/`IsNot`/`Answered`/`NotAnswered` over earlier questions' option values) evaluate true. Evaluated by the pure `SurveyBranchingEvaluator`.
- A **SurveyInvitation** is the per-recipient ledger row for the invited path: one per `(SurveyId, UserId)`. It carries send/reminder funnel state (`SentAt`, `LatestEmailStatus`, `ReminderSentAt`, `Started`, `Completed`) — all flags/timestamps about *participation*, never about *answer content*.
- A **SurveyResponse** is one submitted (or, for Identified, in-progress) answer set, tagged with its **anonymity tier** and **input method** (UserSpecificLink vs Slug). It owns **SurveyAnswers** (selected option values, free text, rating, or Grid row-to-column selections).
- **Anonymity tiers** (`ResponseAnonymity`): **Identified** (linked to the invitee, resumable, the only personal-data tier), **CompletionTracked** (participation counted, answers unlinkable), **Anonymous** (no trace). See Invariants.
- The **public-slug path** (`/Survey/{slug}`) has no emailed token. Logged-out visitors are always Anonymous. Logged-in Humans choose Identified, CompletionTracked, or Anonymous; tracked tiers use the existing per-survey/user participation ledger and all responses retain `InputMethod=Slug`.

- `SurveyService` owns create/update validation, question/image preparation, failed-upload cleanup, persistence and authoring audit.

## Data Model

### Survey

**Table:** `surveys`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Title / Intro / ThankYou | LocalizedText | jsonb (culture → text); default `'{}'::jsonb`. Intro is raw Markdown rendered only through the shared sanitized-Markdown helper. |
| InvitationEmailSubject / InvitationEmailMessage | LocalizedText | optional custom initial-invitation copy; jsonb default `'{}'::jsonb` means use standard localized wording |
| DefaultCulture | string | max 10; fallback culture for resolution |
| AllowAnonymous | bool | gates the anonymity selector and the public slug |
| IsAsociadoVote | bool? | binding Asociado vote (see Invariants); null and false both mean an ordinary survey |
| Status | SurveyStatus | string-converted; Draft / PendingApproval / Open / Closed |
| OpensAt / ClosesAt | Instant? | optional open/close window; `ClosesAt` in the past means Closed (see Invariants) |
| AudienceType | SurveyAudienceType? | string-converted; null = no audience |
| AudienceTeamId | Guid? | bare FK → Team (when `AudienceType = Team`) — **FK only**, no nav, no cross-section EF FK constraint |
| AudienceLoggedInSince | Instant? | cutoff (when `AudienceType = LoggedInSince`); users with `LastSignInAt >= cutoff` match, `null` LastSignInAt never matches |
| PublicSlug | string? | max 80; shareable answering link; identified surveys require sign-in and current audience access; null = invite-only |
| PublicStartedCount | int | slug-path "started" funnel counter (no per-person anchor) |
| CreatedByUserId | Guid | bare FK → User — **FK only**, no nav, resolved via `IUserService` |
| OwnerKind / OwnerId | string? (max 40) / Guid? | the work group the survey was made for (`"Workgroup"`, bare id); null = made for no group |
| ShareResults | bool? | true: once Closed, anyone signed in sees the totals (no written answers, no names); null/false: not shared |
| SubmittedAt | Instant? | stamped entering PendingApproval; cleared on approve/reject |
| RejectionNote | string? | max 4000; validated before rejection persists; invalid notes remain in the queue form for correction; the reviewer's note when a submission is rejected back to Draft; cleared on resubmit/approve |
| CreatedAt / UpdatedAt | Instant | |

**Indexes:** `Status`; `PublicSlug` unique (filtered to non-null).

"Which cultures have content" is **derived** from the `LocalizedText` dictionaries — there is no `Cultures` column.

### SurveyQuestion

**Table:** `survey_questions` — aggregate-local to `surveys` (`Survey.Questions ↔ SurveyQuestion.Survey`, Cascade; legal `.Include` inside the repository).

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| SurveyId | Guid | FK → Survey, Cascade |
| PageNumber / Order | int | page sequencing |
| Type | SurveyQuestionType | string-converted |
| Prompt / HelpText / RatingMinLabel / RatingMaxLabel | LocalizedText | jsonb |
| IsRequired | bool | |
| RatingMin / RatingMax | int? | rating-question range |
| GridSelectionMode | GridSelectionMode? | string-converted; Single / Multiple for Grid questions |
| GridRows | List&lt;SurveyGridRow&gt;? | jsonb; ordered stable row `Value` + localized label |
| InformationImages | List&lt;SurveyInformationImage&gt;? | nullable jsonb; up to five public storage keys with localized label and alt text |
| RankedSettings | RankedQuestionSettings? | jsonb; allow equal ranks, allow reject, official method; RankedChoice only, frozen at the first saved answer |
| RankedUnavailableOptionValues | List&lt;string&gt;? | jsonb; option values struck from the count after close; never rewrites a ballot |
| ShowIf | BranchCondition? | jsonb skip-logic |
| Comment | SurveyCommentSettings? | jsonb; Single/Multi choice comment box: localized prompt plus trigger option values (empty = any option); null = no comment |

**Index:** `(SurveyId, PageNumber, Order)`.

### SurveyQuestionOption

**Table:** `survey_question_options` — aggregate-local to `survey_questions` (Cascade).

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| QuestionId | Guid | FK → SurveyQuestion, Cascade |
| Order | int | |
| Value | string | max 100; create/update refuse overlong keys before persistence without truncating; stable machine key (not localised; used as branching/export join key, or as a Grid column key) |
| Label | LocalizedText | jsonb |

### SurveyInvitation

**Table:** `survey_invitations`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| SurveyId | Guid | FK → Survey |
| UserId | Guid | bare FK → User — **FK only**, no nav, no cross-section EF FK constraint |
| SentAt | Instant? | when the invite email was queued |
| LatestEmailStatus | EmailOutboxStatus? | string-converted; `Queued` at enqueue, `Failed` on synchronous send exception |
| ReminderSentAt | Instant? | stamped when the one-time 7-day reminder fires (idempotency anchor) |
| Completed | bool | **flag only — NO completion timestamp** (see Invariants) |
| Started | bool | funnel "started"; set on first advance past intro; **bool only, no timestamp** |
| CreatedAt | Instant | |

**Indexes:** unique `(SurveyId, UserId)` (one ledger row per recipient); `(SurveyId, Completed, SentAt)` (reminder sweep). No `UpdatedAt` column (timing side-channel).

### SurveyResponse

**Table:** `survey_responses`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| SurveyId | Guid | FK → Survey |
| InvitationId | Guid? | set **ONLY** for Identified; intra-section FK → SurveyInvitation, SetNull |
| UserId | Guid? | set **ONLY** for Identified; bare FK → User — **FK only**, no nav, no cross-section EF FK constraint |
| Anonymity | ResponseAnonymity | string-converted |
| InputMethod | SurveyInputMethod | string-converted; UserSpecificLink / Slug |
| Culture | string | max 10; the culture the response was answered in |
| SubmittedAt | Instant? | null = in-progress Identified draft (resumable); set at final submit |

**Indexes:** `SurveyId`; `(SurveyId, UserId)` (resume lookup).

### SurveyAnswer

**Table:** `survey_answers` — aggregate-local to `survey_responses` (Cascade).

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| ResponseId | Guid | FK → SurveyResponse, Cascade |
| QuestionId | Guid | FK → SurveyQuestion, Restrict |
| SelectedOptionValues | List&lt;string&gt; | jsonb; stable option `Value`s |
| TextValue | string? | max 4000 |
| RatingValue | int? | |
| GridSelections | Dictionary&lt;string, List&lt;string&gt;&gt;? | jsonb; stable row key → selected stable column keys |
| RankedValue | RankedAnswer? | jsonb; ordered rank groups of stable option values plus a rejected set |

### Enums

| Enum | Values |
|------|--------|
| SurveyStatus | Draft, PendingApproval, Open, Closed |
| SurveyQuestionType | SingleChoice, MultiChoice, ShortText, LongText, Rating, Grid, Information, RankedChoice |
| GridSelectionMode | Single, Multiple |
| ResponseAnonymity | Identified, CompletionTracked, Anonymous |
| SurveyInputMethod | UserSpecificLink, Slug |
| SurveyAudienceType | Team, AllActiveMembers, TicketHolders, ShiftParticipants, LoggedInSince, Asociados |
| BranchCombine | All, Any |
| BranchOperator | Is, IsNot, Answered, NotAnswered |

`LocalizedText` (culture → text), `SurveyGridRow`, `SurveyInformationImage`, `RankedQuestionSettings`, `RankedAnswer`, and `BranchCondition`/`BranchClause` are section-owned value objects in `src/Sections/Humans.Surveys/Domain/`; all are persisted as jsonb.

## Routing

- **`/Survey/Admin/*`** — `SurveyAdminController` (any Human with an approved profile, `PolicyNames.AppAccess`): index (author-scoped: an author sees only their own surveys; Surveys Admin, Board and Admin see all), builder (create/edit a Draft they own; submit for approval), preview, preview-email-to-self, send, results, CSV/JSON export. Surveys Admin/Admin only: open/close, send invitations, post-close ranked-option availability, export on surveys they don't own, and approve-and-send or reject-with-note a `PendingApproval` submission. Surveys Admin, Board and Admin: the official link, the Send page, results and preview on surveys they don't own, and the approval queue at `/Survey/Admin/Queue`. A survey anyone can answer (public slug and anonymous responses allowed) shows a "Public" pill beside its status, linking the absolute `/Survey/{slug}` URL. Per-survey ownership and the approval gate are enforced by `SurveyAuthorizationHandler` (design-rules.md, *Authorization*), never by view filtering; `SurveyService` re-checks ownership on every edit path (`UpdateAsync`, translation pre-fill, ranked availability), so an edit the handler refuses is refused whoever the caller is. Preview wizard banners, their email-send control and the email-preview page use the site UI language in all supported cultures. Builder and results status badges reuse the localized survey-status captions. The authoring question-type selector localizes all eight captions in all supported cultures while posting the unchanged enum values. Their breadcrumb navigation labels use the site UI language in all supported cultures. Ranked-result sensitivity tables localize method captions in all supported cultures; the official-method highlight uses the result identity rather than English caption text. Ordinary authors’ create/save and preview-email notices use the site UI language in all supported cultures. Create/update validation returns internal refusal keys and arguments before persistence; the builder retains entered fields for correction. Failed image validation or later definition validation cleans newly uploaded files with an uncancelled token. After a persistence error, uploads are removed only when an uncancelled read confirms no survey exists; an existing survey or failed verification preserves them and the original error. A failed verification logs Error with the exception and survey ID. Dependency diagnostics stay in logs; a failed machine fill on the Translate page, including I/O, HTTP or provider cancellation failures, reports the failure without exposing exception text. I/O, HTTP and provider cancellation failures log Error with the original exception. Invalid public URL slugs (blank, reserved or over 80 Unicode characters) resolve as not found; authoring keeps its strict rejection before uploads and writes. Preview errors (missing survey, missing notification address, failed queueing) return ordinary refusal keys localized by the controller, independently of the invitation’s recipient language. Save and preview refusal results log Warning with applicable survey/user identifiers and retain localized feedback. Unexpected dependency failures propagate to normal error handling rather than being presented as validation refusals. The builder's **Save and review recipients** action continues to the Send page; a Draft with net-new recipients can be opened there before the separate invitation confirmation.
- **`/Survey/Admin/Check/{id}`** — the wording check, the step before a survey goes out. Submit (owner of a Draft),
  Open from Draft and Approve-and-send all lead here, and the page holds the real Submit, Open and Approve buttons; the
  builder's Submit and Open save the draft first. Reopening a Closed survey and Reject do not pass through it. The check
  loads after the page from `Check/{id}/Result`, so a slow or failed model call never holds up the buttons;
  `Check/{id}/Accept` saves one suggested rewrite.
- **`/Survey/Answer?t={token}`** — `SurveyController` invited wizard (token carries identity; never the current principal).
- **`/Survey/{slug}`** — `SurveyController` public wizard: logged-out visitors are Anonymous; logged-in Humans choose how they are represented. Literal segments `Admin`/`Answer` are **reserved slugs** and resolve before `{slug}`.
- **`/api/backdoor/surveys/*`** — `BackdoorSurveysController` in `Humans.Backdoor` (key-authed, read-only; reads this section through `ISurveyAnalysisRead`).

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Author (any Human with an approved profile, `PolicyNames.AppAccess`) | Create a survey for no group or for a work group they coordinate. Create/edit a Draft survey they run (may be Identified — not forced anonymous), preview it — the respondent renderings and an invitation email to themselves — submit it for Surveys Admin approval, view their own results/export only after that survey closes. Cannot see or act on anyone else's survey; cannot see their own results before closing. |
| Surveys Admin, Admin (`SurveysPolicies.Manage`) | Everything an author can do on every survey, plus: open/close directly, send invitations, approve-and-send or reject-with-note any `PendingApproval` submission (from the approval queue, the builder header, or the Send page), view results + Identified drill-down, export CSV/JSON, for every survey regardless of author. |
| Work group coordinator (holds `Surveys.Manage` on the group) | Runs the group's surveys as the author does: make one for the group, edit the Draft, preview, submit, and export the results after it closes. The maker has no access of their own once a survey is made for a group. A Dormant (finished) group keeps its coordinators' access. |
| Work group member (holds `Surveys.View` on the group; `Surveys.Manage` includes it) | Sees the group's surveys in the list, previews them, and reads their results, with names, after they close. Cannot make, edit or submit one, and cannot export. |
| Board (`SurveysPolicies.Read`) | Reads every survey: the index, previews, the approval queue, the Send page's recipients and the results with Identified drill-down. Changes nothing and downloads nothing on surveys it did not author. |
| Invited member | Answer their invited survey via the tokenised link; choose anonymity tier when `AllowAnonymous`; resume an unfinished Identified draft. Reachable even for non-members (the controller is `[AllowAnonymous]`, which the membership gate passes through). |
| Public visitor | Logged out: always Anonymous. Logged in: choose Identified, CompletionTracked, or Anonymous. All public-link responses use `InputMethod=Slug`. |
| API (key auth) | List surveys, get a definition, read responses (`?format=md`/json) and aggregates via `/api/backdoor/surveys` — read-only. The controller lives in `Humans.Backdoor` and reads this section through `ISurveyAnalysisRead` (nobodies-collective/Humans#1128); the key is the caller's personal one, 401 when missing, unknown or revoked. |

## Invariants

- Survey authoring actions and resource authorization resolve signed-in accounts through Users. Merged sessions use the survivor for ownership, authoring, official links, previews and export audit actors. Missing accounts are refused; identity-read cancellation propagates before mutation. Author-only submission, draft-only editing, closed-only author results and Board/Admin permissions retain their existing rules. Public-answer wizard identity and anonymity checks are unchanged.

- Question aggregates carry authored page and position metadata without display sorting. The results builder and Backdoor aggregate projection order questions by page, then position. Choice option counts likewise carry authored positions for these consumers to order; grid columns remain aligned with their cells.
- Identified response data includes submission time and response-id metadata without display ordering. The results builder orders respondents by submission time, then response id. Anonymous/unattributed ballot ordering and identity-disclosure gates are unchanged.
- **Admin results read in survey order.** Questions are numbered Q1..n by page, then position, and show their help text. A question whose `ShowIf` is a single `Is` clause on an earlier Single/Multi choice question is a follow-up: it renders inside that question's card with the options that trigger it, and its free-text answers group by the respondent's chosen parent options. Grouped comments never carry names, in any scope. Choice counts use a compact table, never page-wide bars. Respondent and unattributed-ballot answers follow survey order, with answered follow-ups nested under their parent answer.
- **Wording check.** One `ILLMsService` call (caller `Surveys`, default model, structured JSON) reads the draft in its
  default language with audience facts computed in code (`SurveyAudience.DescribeAsync`): recipient and team counts,
  who reads named answers as a count (for a work group's survey, its members rather than the author), how many recipients the author or those readers coordinate (a coordinator
  coordinates their team and, for a department, its sub-teams), and recipient languages. The generated audience facts contain counts and categories without names or user IDs.
  The model also receives the author’s text, including the introduction, invitation and questions. That text can include names.
  The check returns, per question, what a respondent will hear, findings from a fixed list of twelve, an optional
  off-purpose note and an optional whole-question rewrite; also findings and rewrites for the title and introduction.
  It is advice only: it never blocks submitting, opening or approving, and a failure (out of credit, call failed,
  declined, cut off, unreadable answer) is shown plainly. Unknown finding codes and numbers that are not questions are
  dropped. The first entry for a question number wins. Information blocks keep their positions but need no reading.
  A blank or missing reading counts as unanswered. Show the coverage warning instead of a clean result in that case,
  retain any findings and let the author continue. A rewrite is shown only when the survey would save with it, by the same validation every save runs, and is
  checked again when accepted. Accepting saves through `UpdateAsync`: the field keeps its default-language text only
  (other languages are cleared), an option whose label is unchanged keeps its stable value, and grid, ranked and image
  settings are dropped since a rewrite is only a choice, text or rating question.
- **Write in one language, check, then translate.** The builder shows only the default language; every other
  language travels with the form unseen. `/Survey/Admin/Translate/{id}` (Edit permission; not an Asociado vote out of
  Draft) shows one language beside the default-language text, saves that language (`SaveTranslationsAsync`; a blank
  entry removes the translation) and fills blanks by machine translation (`PreFillTranslationsAsync`). It is linked
  from the builder header and the wording check page. On every `UpdateAsync`, a text whose default-language words
  changed keeps only those words (`SurveyTexts.DropStaleTranslations`), so a translation never describes text that is
  gone; texts are matched by question id, option or row value and image id. A language left blank shows the default.
- A show-if clause cannot name an option its source question no longer has (`Surveys_Validation_BranchOptionMissing`).
- Every non-Information question needs a non-blank prompt; create and update reject an untitled one (`Surveys_Validation_PromptRequired`).

- The approval-queue controller orders pending submissions oldest first, with undated rows first, on both GET and rejection redisplay. The service supplies pending items and author names without display sorting.

- Invited wizard starts reject invalid model binding and undefined anonymity values with HTTP 400 before creating drafts, marking an invitation started or storing wizard state. A malformed privacy choice never silently uses the model’s Identified default.

- UI resource keys use the section prefix `Surveys_` in all supported cultures; reflection-resolved `Enum_` keys retain their type-based names.

- Survey create and update share the editable-field mapping, including normalized invitation copy, prepared questions and public slug. Creation identity/status/timestamps and each path’s validation and upload lifecycle remain owned by that path.

- Invitation send/reminder timestamps on the operator send page use the shared display formatter in Europe/Madrid time, with date ordering and month names following the UI culture; missing stamps remain an em dash.

- **Anonymity encoding** is the load-bearing privacy contract:

  | Tier | `Response.UserId` | `Response.InvitationId` | `Invitation.Completed` | Resume? | In GDPR export / drill-down / API identity |
  |------|------|------|------|------|------|
  | **Identified** | invitee id | invitation id | true | yes (draft, `SubmittedAt` null) | yes — only personal-data tier |
  | **CompletionTracked** | null | null | true (**bool only — no timestamp**) | no | no |
  | **Anonymous** | null | null | false (untouched) | no | no |

  `UserId`/`InvitationId` are written on the response **only** for Identified. CompletionTracked flips the invitation's `Completed` flag (known from the wizard token) without persisting any link on the response.
- **`Completed` is a boolean with no timestamp** and `survey_invitations` has no `UpdatedAt`: recording *when* a CompletionTracked invitee finished would correlate (user-linked) with the unattributed response's `SubmittedAt` and re-identify them.
- An invitation link that does not open the survey logs its one exact reason (no token, undecryptable token, expired token, invitation gone, survey gone at Warning; already answered at Information) without an exception stack or token value, and the visitor sees a page for that same reason.
- Public identified starts derive the draft ID and restored answers from the same draft lookup; new and resumed drafts share the identified creation flow. Invited and public resume use `SurveyWizardFlow` to restore stored answers into wizard state, including copied choice/grid collections and ranked ballots. CompletionTracked may copy saved answers without linking the draft ID.
- **Resume is Identified-only.** An in-progress Identified response is a persisted draft (`SubmittedAt is null`), found by `(SurveyId, UserId, SubmittedAt is null)`. CompletionTracked/Anonymous carry no link, are held in session, and **restart** on reopen. Invited drafts restore wizard state and redirect directly to the first visible wizard page; the intro has no resume branch.
- **Response persistence is serialized in-process.** Invited and public Identified starts share the gate across draft lookup and insertion, so overlapping starts resume one draft. A concurrent double-submit cannot insert two unlinked CompletionTracked ballots: the second finalizer re-reads the completed invitation after the first save and does nothing. Identified draft autosaves share the gate so a stale autosave cannot change a completed response or append extra answers. The gate covers the short persistence step only; anonymity fields and the timestamp-free completion marker stay unchanged.
- **A double-submit or refresh on an already-completed tracked invitation lands on the thank-you page, not a 500.** `AdvanceWizardAsync` treats `PrepareSubmissionAsync` reporting the invitation already `Completed` as a normal `Submitted` outcome (the controller clears the session and redirects). Final submission runs only through the wizard; there is no separate submission entry point.
- **The thank-you page reads a session completion marker, not the link.** Submit flips `Invitation.Completed`, after which the invite token no longer resolves — so the redirect to thank-you leaves `SurveyCompletion(SurveyId, Culture)` under `survey-thankyou:{token}` / `survey-thankyou:slug:{slug}`, and the page renders the authored copy in the language the respondent *answered* in (not their site UI culture). A thank-you link opened without a marker falls back to resolving the token/slug.
- **A survey with nothing left to show says so; it never reports itself as completed.** When the wizard reaches a page whose questions are all hidden and there is no next visible page, the respondent gets the `Closed` view with `Reason = "empty"` — not the thank-you page. Nothing has been submitted at that point, so no completion marker is written and the session is left alone. Reaching this state usually means the survey has no questions, or its branching hides all of them, and it is meant to be visible as such rather than disguised as a finished response.
- **Branching is server-side and authoritative.** A null `ShowIf` is visible; hidden questions are never treated as required; at submit the full branching is re-evaluated and answers to hidden questions are **dropped/rejected** (the client cannot smuggle them). Author-save rejects `ShowIf` forward-references (`SurveyBranchingEvaluator.ValidateNoForwardReferences`).
- **Grid questions are bounded matrices.** A Grid has at least one localized row, one to five localized columns, and a `Single` or `Multiple` selection mode. Row and column keys are non-blank and unique. A required Grid is complete only when every row has a valid selection; `Single` permits exactly one column per row. Posted selections are normalized against the current authored schema before autosave/submission: unknown rows/columns are discarded, choices deduplicated and Single rows reduced to their first valid column. Final submission reloads the definition and revalidates all visible required questions. Builder collections use stable non-sequential keys, and translation prefill includes row/column labels without overwriting authored text.
- **Grid, Information and RankedChoice questions may be branch targets, never branch sources.** Each can carry its own `ShowIf`, but author-save rejects any branch clause that references one — none yields the flat option set a clause matches on.
- **Post-close ranked availability returns save results.** Missing surveys, votes that are not Closed and missing/non-ranked questions return expected refusals before mutation. The Surveys Admin results action logs Warning and displays the refusal; unexpected dependency failures propagate. Successful changes retain normalization to known option values, recounts and the survey update audit.
- RankedChoice is available in ordinary surveys and mixed-question Asociado votes. Settings default to equal ranks allowed and Reject disabled. The official method, exact tie-break and sensitivity-count algorithms have one contract in [ranked-choice voting](features/ranked-choice-voting.md#counting-precommitment). Counting uses active candidates without rewriting stored ballots; closed results retain all-options and available-only outcomes. Availability changes are reversible and audited.
- An Asociado vote requires the current Asociados audience and fixed CompletionTracked representation. Current eligibility is checked at entry, each wizard read/write and final submission. Its definition/audience cannot be edited outside Draft; closed votes cannot reopen. Counting-affecting ranked definition (question identities/count, candidate values/order and settings) freezes after the first saved answer, including a draft; the builder disables those controls. Ordinary updates preserve unavailable-option state; only the post-close availability action changes it. Asociado answer-derived results are embargoed for every question type until Closed; ordinary survey results remain live under their normal access policy. Before opening, the builder explains the eligibility, unlinkable-ballot, whole-definition lock, embargo and no-reopen consequences; respondents see a binding-vote notice on the intro and question pages.
- **Ranked ballots are validated before persistence.** Wizard capture and final submission reject repeated options, disallowed equal ranks, and disallowed rejection against the authored settings. Pairwise and Borda counting share one preference-tier builder: active ranked groups first, then unranked candidates, then rejected candidates; equal ranks remain tied.
- **Answers follow the current question schema.** Wizard posts with repeated entries for a visible question return localized invalid-answer feedback before autosave or navigation; neither entry nor a previous answer survives for that question. Unknown or off-page entries remain ignored. Wizard capture and final submission discard fields belonging to other question types, remove unknown/duplicate choice values, reject multiple selections for SingleChoice, and reject ratings outside the authored range (default 1–5). ShortText and LongText answers allow at most 4,000 Unicode characters, matching the database limit. Overlong text returns the existing localized invalid-answer feedback before autosave or submission and stays in the wizard for correction; it is never truncated. Final branching uses normalized answers; removed options cannot satisfy requiredness or branching after a definition change. The authoritative submission reload returns the existing NotFound, Closed or Ineligible outcome when the survey disappears, its response window expires, or voting identity/eligibility is no longer valid. These refusals finalize no response or invitation, log Warning with survey/outcome and no exception stack, and reach the existing respondent feedback instead of throwing. The internal `SurveyAnswerNormalization` helper owns the shared, side-effect-free normalization rules. It returns explicit refusal reasons for single-choice, rating, text-length and ranked-ballot guards; wizard capture and final submission keep the same invalid-answer IDs and correction state without exception-based validation. Existing stored historical answers remain unchanged.
- **Wizard page posts reject malformed values, not missing optional ones.** A page post whose values fail to bind (non-numeric page or rating, unparseable question id) is a 400 before the wizard advances. `Token` (absent on the public path) and blank grid-row / ranked-option keys are `[ValidateNever]`, so their implicit non-nullable `[Required]` never rejects an honest post.
- Rating authoring rejects a minimum above the maximum before create/update persistence, applying the respondent defaults of 1 and 5 when bounds are omitted. Equal bounds remain valid.
- Rating controls use the question's localized prompt as their accessible group label on answering and preview pages. Result averages use the viewer's UI decimal separator and retain one fractional digit; unanswered ratings have no average. Rating controls and result distributions enumerate inclusive integer bounds without wrapping when the upper bound is `int.MaxValue`. Result distributions use the same omitted-bound defaults as answering and validation (minimum 1, maximum 5), retaining zero-count buckets even when there are no answers.
- Invitation rows and identified-result headings render current human identities through `Human`, without profile links. Anonymous, completion-tracked and secret-ballot results never render respondent identities; existing scope and embargo gates remain authoritative.
- **Grid result percentages are row-local.** Each cell's percentage uses respondents who answered that row as its denominator. Results retain the current authored matrix. The admin results page can aggregate Combined, Identified/CompletionTracked ("unique"), or Anonymous responses; participation cards and funnel remain combined. The JSON download stores question/Grid metadata once in its top-level schema and keeps each response answer to stable keys/values. CSV/Markdown export, the analysis API, and GDPR export retain raw stored row/column keys just as choice exports retain `SelectedOptionValues`, alongside best-effort labels in the survey's default culture; removed definitions fall back to their raw keys instead of hiding historical answers.
- **Response rate belongs to the invited pool.** It is completed sent invitations divided by sent invitations, using the participation ledger rather than submitted-response rows. Results derive invited, completed-invitation and started counts from one survey-local ledger read. Identified and CompletionTracked invited completions count; Anonymous responses and public participation rows with no `SentAt` do not.
- **Information items are context, not answers.** They share question ordering, paging, translation, preview, and conditional visibility, but are never required, never branch sources, emit no answer input, and are omitted from results and response exports. Markdown uses the shared sanitizer. Images are public `IFileStorage` objects under `uploads/surveys/`, capped at five; the builder route permits 55 MB for five 10 MB images plus multipart overhead; their displayed upload filenames are normalized to a basename of at most 256 characters; and their builder upload form warns that URLs can be shared outside the survey. Reserved public slugs and slugs longer than 80 Unicode characters (after trimming) are rejected before any image upload or database write on create or update.
- Information items require Markdown or at least one image; image labels and alt text need authored content. One image renders as a labelled figure, multiple images as accessible tabs with a no-script vertical fallback, through the same respondent/preview partial. Definition snapshots carry their Markdown and public image metadata. The builder uses multipart submission, JPEG/PNG/WebP uploads and non-sequential collection keys; posted DOM order determines question order within each page. Images use `uploads/surveys/{surveyId}/{questionId}/{imageId}.{extension}` with a fresh identity/key for replacement. Upload rejection cleans new files best-effort; after a persistence failure cleanup deletes them only if a fresh read finds no survey row. Existing-survey versions, including removed/replaced files, are retained to avoid deleting keys another editor may still reference.
- Intro stores raw Markdown in the existing localized field and uses Base's shared editor and sanitized renderer in respondent and preview views, including the shared soft-line-break behavior. Plain text remains valid. The builder refreshes visible CodeMirror editors when the default language changes. Translation prefill copies localized text with case-insensitive culture keys and fills only blanks, including intro, custom invitation copy and Information labels/alt text. Authors review translated Markdown punctuation; translation does not promise to preserve it. Titles, prompts, options and thank-you copy remain plain text.
- **Question help text is sanitized Markdown.** Existing plain text remains valid; respondent and preview rendering use the shared Markdown renderer/sanitizer. Prompts remain plain text.
- **The invitation email's custom message has a builder-time "Preview" button** (distinct from the send-a-preview-to-self flow below) that renders the typed Markdown through the shared `_EmailComposer` component, which posts to Email's `POST /Email/PreviewMarkdown` endpoint (`IEmailPreviewManagement.RenderMarkdown`, section-internal) — no invitation is sent and no outbox row is created.
- **Active-member audiences follow account access.** `AllActiveMembers` includes real, non-deletion-pending accounts with `UserState.Active`; the Consent Admin review does not gate it. `ShiftParticipants` starts with that same set and requires an active-event shift commitment. Suspended, rejected, incomplete, deleted and merged accounts are excluded.
- Invitation previews and sends share recipient filtering: missing accounts, tombstones, archived IDs that resolve to another account, and blank notification addresses do not count or receive invitations. New invitations use only the selected live ID; archived credentials are never redirected to the survivor. Reminders also refuse tombstones and retain their exact-ID guard, leaving skipped invitations unstamped. Frozen participation rows and their merged-survivor exclusions remain unchanged.
- Invitation, reminder and preview email require a nonblank notification address. Blank addresses follow the existing missing-email path: invitations are not created, reminder delivery is not stamped, and previews return the existing no-email refusal before rendering or queueing.
- **Invitation send is additive with at-least-once delivery.** Each send resolves the audience and skips invitations whose `SentAt` records outbox acceptance. Failed unsent rows are reused on retry, including public participation rows; **sends never revoke**. `SentAt` is stamped only after enqueue acceptance. An uncertain enqueue or a failed post-enqueue status save can cause a duplicate email on retry. The Send page previews that exact net-new count, not the raw audience size. Preview and send each load the participation ledger once, deriving sent invitees, merged-account exclusions and completed public participants from the same rows; sending also reuses those rows for unsent retries. Missing surveys, non-Open status and invalid audience configuration return expected send refusals before writes; the Send page displays those reasons with Warning logs. Unexpected dependency exceptions propagate rather than becoming refusal text. Requires the survey Open with a valid audience configuration (`Team` requires a team; `LoggedInSince` requires a cutoff date). Invites are operational (`MessageCategory.System`, always-send) — surveys are never marketing.
- Intro, page, thank-you, email-render and preview-email-send actions share one survey lookup and Preview authorization gate; email actions still require a signed-in actor before that lookup.
- **Survey preview is side-effect-free and status-independent.** An author may rehearse their own
  survey — Draft, Open, or Closed — through the respondent views, and Surveys Admin, Board and Admin may rehearse any;
  `SurveyOperation.Preview` refuses a survey you neither wrote nor administer. Preview page
  navigation is GET-only, displays
  all authored conditional questions for inspection, and never creates an invitation, response, draft,
  reminder, completion, or funnel event. The final Submit control is disabled.
- **Preview email reuses the real invitation pipeline without joining its ledger.** It targets the
  rehearsing user's own canonical notification email and account ID, refusing missing or tombstoned
  accounts with the existing preview refusal before rendering or queueing, and uses
  `SurveysEmails.SurveyInvitation` + `IEmailService.SendAsync`. Its seven-day signed token has a
  distinct Data Protection purpose, retains the recipient's resolved culture, and redirects
  `/Survey/Answer` to the protected preview route; no `SurveyInvitation` row is created.
- Custom invitation subject is a single line of at most 200 characters per culture; message is at most 4,000. Saved copy is trimmed and resolved in the recipient's supported preferred culture with the survey default as fallback. Complete email GET preview and self-send share `SurveyPreviewEmailService`'s message construction; the GET uses Email's read-only final-body renderer while self-send queues that message. The builder composer previews unsaved typed copy rather than the saved survey's full invitation.
- **Invitation copy is optional, localized, and sanitized Markdown.** Authors may replace the initial
  invitation subject and message, while Humans retains the greeting, survey-title heading, generated
  answer-link button, sign-off, template key, and System routing policy. Blank custom fields preserve
  the standard localized wording. Messages are rendered through the shared sanitized-Markdown
  renderer (Base) — `https://` images and an author's Markdown link both survive as `<img src>`/
  `<a href>`, while anything the sanitizer rejects (scripts, unsafe attributes, non-`https://` image
  sources) does not. Reminder customization is not supported.
- **Invitation and reminder emails say the link is personal.** Both carry a fixed notice under the
  answer button asking the invitee not to forward it; when the survey has a public slug the notice
  also gives the shareable `/Survey/{slug}` link. Custom invitation copy does not replace the notice.
- **Reminder titles use the recipient’s language.** Invitations and reminders resolve authored titles in the supported preferred language, falling back to the survey’s default language; a missing translation falls back through `LocalizedText.Resolve`. Survey metadata is loaded once per sweep, but titles are resolved for each recipient.
- **Unanswered surveys show in Home's things to do.** `ISectionThingsToDo` contributes one entry per answerable survey (`SurveyWizardFlow.IsAnswerable`) the Human holds an incomplete ledger row for (`SurveyService.GetUnansweredAsync`): the personal token link for an emailed invitation, the public slug for an unsent public-link participation. The entry is gone once `Completed` is set or the survey stops being answerable. Asociado-vote eligibility is not re-checked here; the answer page still refuses.
- **Exactly one reminder, and only while the survey can still be answered.** The 7-day reminder fires once per invitee (`Completed == false`, `SentAt ≥ 7 days ago`, `ReminderSentAt is null`), stamping `ReminderSentAt` so it never repeats. The sweep re-checks `SurveyWizardFlow.IsAnswerable` per survey — Open alone is not enough, since a reminder outside the `OpensAt`/`ClosesAt` window would link to the Closed page and spend the invitee's one stamp doing it.
- **Shareable slugs support both anonymous and identified surveys.** When `AllowAnonymous` is true, logged-out visitors are Anonymous and logged-in Humans may choose Identified, CompletionTracked, or Anonymous. A logged-in visitor’s missing or invalid tier choice is refused before tracking, draft creation, funnel counts or session writes; omission cannot silently attach identity. When it is false, the visitor must sign in and must currently belong to the configured audience (or may be any logged-in Human when no audience is configured). Ordinary surveys then force Identified; Asociado votes force CompletionTracked after verifying current Asociado eligibility. Slug access is rechecked on entry and every wizard GET/POST. All representations use `InputMethod=Slug`. Reserved slugs `admin`/`answer` are rejected by the builder and 404 on the answer path.
- **Eligibility is judged on the stored id.** `IsEligibleAsociadoAsync(userId)` is only ever called with an id a draft, invitation, wizard state or response is stored under, and it is false when that id resolves to another user: an archived id's survivor may be eligible, but answering under the archived id would give one Asociado two ballots. Invitations are never re-pointed on merge, so the audience count and the invite send compare the live audience against the invited ids and their survivors, and the reminder sweep leaves an invitation held by a merged-away id alone.
- **Asociado ballots are eligibility-tracked but unlinkable.** The participation ledger records which eligible Asociado completed the vote and blocks a second submission, but the final CompletionTracked response stores neither `UserId` nor `InvitationId`, and the ledger stores no completion timestamp. Open results remain embargoed. After close, individual ballots may be inspected without names or timestamps; exports and the Backdoor API suppress identity and submission timestamps for all Asociado-vote rows, ordered by response id rather than submission time.
- **Tracked completion follows the human’s merge chain.** A completed participation row on any current or archived account prevents another Identified or CompletionTracked public start or final submission, including an Asociado ballot. The finalization lock rechecks the chain after submission preparation, so a second in-flight session cannot add another tracked response. Participation and response rows retain their original attribution; Anonymous submissions remain repeatable.
- **Tracked public wizard state is principal-bound.** Identified/CompletionTracked slug sessions continue only while the current authenticated Human matches the state’s `UserId`; logout or account switching clears that slug state before any answers render or submit. Fully Anonymous state remains principal-independent.
- **An Identified draft follows its final entry path and privacy choice.** Autosave and final submission stamp the active route and culture, so a draft resumed through a token or slug lands in the correct funnel. Choosing CompletionTracked retires the personal draft and answers when the unlinkable response is submitted.
- **CompletionTracked public participation has no correlatable start time.** A newly created unsent ledger row uses a shared epoch `CreatedAt` sentinel rather than the Human's actual public-start time.
- **Public participation rows are not emailed invitations until email is actually prepared.** A logged-in tracked public start may create a `survey_invitations` ledger row with `SentAt = null`. It is excluded from invited counts/status/reminders. If still incomplete, a later send upgrades that same row by stamping `SentAt` and queue status; if already completed through the public link, the Human is excluded rather than emailed a spent token. Preview and send share an alias-aware exclusion set for emailed invitees and completed public participants, so completing under an archived account also excludes its survivor. Incomplete unsent participation remains eligible.
- **Choice questions need at least one option with nonblank, unique values.** Create and edit reject empty option lists and blank or duplicate values for SingleChoice and MultiChoice before persistence, using the same stable-value validation as ranked and grid options. `AnswerState.IsAnswered` (`SurveyWizardFlow.cs`) counts an answer only when the option value is non-empty, and `SurveyQuestionOption.Value` defaults to `string.Empty` — an option saved with a blank `Value` makes a required question unsubmittable and cannot be named by a `ShowIf` clause.
- Question, option and Information-image identities are unique within each kind across the survey. Create and edit refuse repeated identities before persistence; labels may repeat on distinct items. A refused save retains existing images and cleans newly uploaded files through the existing compensation path.
- **Options carry no free-text flag.** `SurveyQuestionOption` is `Order` + `Value` + `Label` only. A Single/Multi choice question may instead ask for a comment (`SurveyQuestion.Comment`: a localized prompt plus trigger option values, empty meaning any option). The answer page shows the comment box once a trigger option is picked (preview always shows it); the comment is stored as the choice answer's `TextValue` and kept only while a trigger option is selected, so requiredness and branching still see the choice alone. Trigger values must be the question's own options. Results group comments under the chosen options without names; respondent views show the comment beside the choice; CSV/Markdown exports add a "(comment)" column and the JSON export and definition snapshot carry the prompt and text, and the API carries the text on response rows.
- Builder create/update submissions require explicit anonymous-response and Asociado-vote flags. Missing flags redisplay validation errors and log a Warning before definition writes, rather than defaulting either setting to false. Explicit false values remain valid; existing vote-mode locks and approval rules still govern accepted edits. Nested questions also require their posted page, type, branch combination and both ranked flags; each branch-clause row requires its operator. Omitting these fields cannot silently flatten pages or replace authored question and branching settings with defaults. Unchecked required-question checkboxes and conditional rating/grid settings retain their existing semantics.
- **The anonymity chooser pre-selects Identified.** The answer view model defaults `Anonymity` to `ResponseAnonymity.Identified` and `Views/Survey/Intro.cshtml` marks that radio `checked`; the unlinked tiers are opt-in per respondent. Invited start forms must post an explicit anonymity tier, including the hidden tier when no selector is shown. Missing or invalid tiers return 400 and log a Warning without the invitation token, before context lookup, wizard/session changes, draft creation or invitation-start stamping.
- **Self-service authoring runs behind an approval gate (Workgroups §11 — Surveys never references Workgroups).** Any Human with an approved profile may create/edit a Draft survey they own. The status machine is exactly: Draft → PendingApproval (author, their own Draft only); PendingApproval → Open (Surveys Admin/Admin only, via **Approve and send** — opens the survey and sends invitations in one step); PendingApproval → Draft (Surveys Admin/Admin only, reject, requires a non-empty note stamped into `RejectionNote`). Surveys Admin/Admin retain the pre-existing direct Draft → Open path (unaffected by this gate). Direct open/close return expected guard refusals as internal results; their controller logs Warning and displays the reason, while unexpected dependency exceptions propagate. Open-and-send continues to the Send page only after a successful open; a refused open returns to Edit. Both status verbs that could walk a submission back out of the gate refuse it: `OpenAsync` and `CloseAsync` each return a refusal for a `PendingApproval` survey, so approve and reject are the only exits and `PendingApproval → Closed → Open` is not a route to an unapproved Open survey. **Approve and send** also resolves the audience to real recipients before persisting the approval, so a well-formed audience that resolves to nobody — a Team whose team is gone — fails while the survey is still in the queue rather than opening with no one invited. Approval and rejection return expected guard refusals as internal results; the queue displays those reasons with Warning logs and retains rejected note text for correction. Unexpected dependency exceptions propagate instead of being presented as review refusals. Per-recipient send failures are recorded for retry. Audience preparation remains cancellable; once invitation writes begin, the batch finishes independently of request cancellation. Every transition writes an audit entry (`SurveysAuditActions.SurveySubmittedForApproval` / `SurveyApproved` / `SurveyRejected`).
- **Single-repo ownership.** Only `SurveyRepository` touches the six `survey_*` tables; a `survey_*` table appears in no other repository.
- **Cross-domain refs are bare `Guid` FK columns** — no navigation properties, no `[Obsolete]` navs, and no cross-section EF FK constraints. Display data (creator/respondent names, recipient languages/emails) is stitched into DTOs by the service via other sections' `I<Section>Service` contracts.

- All five public slug actions reuse the authoring/lookup slug validator before accessing wizard sessions or services. Blank, overlong and reserved slugs return 404; the controller keeps no separate reserved-word list.

## Negative Access Rules

- Code outside `SurveyRepository` (and the section's services above it) **cannot** read/write `survey_*` tables; other sections **cannot** inject `ISurveyRepository` — it is `internal` (HUM0034), so cross-section injection does not compile.
- Survey code **cannot** reach into other sections' data or repositories — cross-section data comes **only** through the public interfaces listed under Architecture.
- Results, exports, and the API **cannot** expose respondent identity for CompletionTracked or Anonymous responses, or for any response belonging to an Asociado vote — `UserId`/`UserName` are populated only for Identified rows in ordinary surveys (enforced server-side regardless of API params).
- The system **cannot** store a completion timestamp for CompletionTracked responses (timing side-channel).
- Individual response submissions **cannot** be audit-logged (would re-link an anonymous answer to a time/actor).
- Logged-out public-slug requests **cannot** carry identity or a non-Anonymous tier. Logged-in public requests cannot attach identity without the respondent's explicit tier choice; CompletionTracked/Anonymous response rows cannot carry identity. `/Survey/Admin` and `/Survey/Answer` **cannot** be claimed as a public slug.
- The `LoggedInSince` audience **cannot** include GDPR-anonymized, deletion-pending, or merged users, or users in `Rejected`/`Suspended`/`AdminSuspended` state — status-walled accounts that can't reach the survey are never invited, even if they logged in after the cutoff (nobodies-collective/Humans#1099).
- A Human without Surveys Admin, Board or Admin who is not the maker of a no-group survey and holds neither key on its group **cannot** view, preview or discover it in the index; without `Surveys.Manage` on its group (or being the maker of a no-group survey) **cannot** edit, submit or export it; and without `Surveys.View` on its group (or being the maker) **cannot** view its results — except the totals of a closed survey with `ShareResults` on — enforced by `SurveyAuthorizationHandler` on direct GET/POST by id, not by view filtering. An author **cannot** see their own results/export before their survey closes, and **cannot** see anyone else's survey at all.
- The wording check page and its result **cannot** be reached by anyone who could not submit, open or approve that
  survey at that moment (so not Board, and not an author whose survey is no longer a Draft); a rewrite **cannot** be
  accepted without `SurveyOperation.Edit`.
- Submission guards return ordinary refusal results for missing surveys, non-authors and non-Drafts before any transition or audit. Author feedback uses the selected UI language; expected refusals log Warning with the survey identifier, while unexpected dependency failures propagate to normal error handling.
- Submit controls appear only for the owner of a Draft, including when a Surveys Admin
  edits another author's draft. Ranked availability controls appear only for Surveys Admin/Admin and
  admin breadcrumbs for Surveys Admin, Board and Admin; authors keep access to their closed results and exports.

## Triggers

- When a survey is created / updated / opened / closed, an audit entry is written via `IAuditLogService.LogAsync` (`SurveysAuditActions.SurveyCreated` / `SurveyUpdated` / `SurveyOpened` / `SurveyClosed`). `SurveyUpdated` descriptions name the changed fields (audience and slug transitions spelled out; question edits collapsed to counts). The internal `SurveyChangeDescription` owns field and question comparisons; `SurveyService` still controls when the audit entry is written.
- When a wording check rewrite is accepted, the ordinary `SurveyUpdated` entry is written, its description prefixed
  "Accepted a wording check rewrite: ".
- When an author submits a Draft for approval, a Surveys Admin approves-and-sends, or rejects with a note, an audit entry is written (`SurveysAuditActions.SurveySubmittedForApproval` / `SurveyApproved` / `SurveyRejected`); the approve/reject entries carry the author as `relatedEntityId`/`AuditSubjectTypes.User`.
- When invitations are sent, net-new `SurveyInvitation` rows are created, each email is queued via `IEmailService.SendAsync` with `SurveysEmails.SurveyInvitation` in the recipient's preferred language (`SentAt`+`LatestEmailStatus=Queued`; `Failed` on a preparation or enqueue exception), and one `SurveysAuditActions.SurveyInvitesSent` entry records processed, queued and failed counts. The processed total includes new rows and reused unsent participation rows; it does not claim successful delivery or new-row creation. Send and approve-and-send show failure feedback when preparation, enqueue or delivery-marker updates fail; approval feedback still states that the survey was approved and opened. Preparation failures are isolated per recipient so later invitations and the audit entry still run. Audience resolution and recipient lookup remain cancellable; invitation writes, email queueing and the batch audit finish independently of request cancellation. Initial invitations use a stable Email delivery ID derived from the template name and invitation ID, separate from the reminder's raw invitation ID. Retries after a lost enqueue acknowledgement or failed invitation marker save reuse the accepted outbox row under Email's existing retention policy; preview sends remain repeatable.
- When the daily `surveys-reminder` recurring job (`SendSurveyReminderJob`, cron `0 9 * * *`) runs, `SurveyInvitationDelivery.SendDueRemindersAsync` queues one `SurveysEmails.SurveyReminder` per due invitee, stamps `ReminderSentAt`, and logs `SurveysAuditActions.SurveyReminderSent` (job actor). Survey metadata lookup, preparation, enqueue and marker failures leave the invitation due for retry and do not abort later reminders; after auditing sent and failed counts, the sweep throws an aggregate failure, so the run shows Failed on `/Cron`. Each invitation uses its ID as the reminder’s stable Email delivery ID, so a retry after a failed marker save reuses the persisted outbox row. Selection and metadata reads retain caller cancellation, with shutdown checkpoints before each invitation and before delivery. A started enqueue and its reminder marker finish with `CancellationToken.None`; cancellation from either detached operation is a delivery failure. Interrupted sweeps audit their completed and failed counts, and earlier failures remain an aggregate failure through shutdown. The job logs shutdown as Warning without an exception or a completion message, then propagates cancellation. The job touches no repository.
- When a response is submitted, the response + answers and `Invitation.Completed` are written in one save for Identified/CompletionTracked. **No audit entry** is written for the submission.
- When the invited wizard advances past the intro, `SurveyResponseService.StartInvitedAsync` sets `Invitation.Started`; on the public path, `StartPublicAsync` increments `Survey.PublicStartedCount`, except when the Human's participation is already complete.
- GDPR export follows `UserInfo.AllUserIds` for Identified responses and invitation rows retained under merged accounts, while authored surveys follow the canonical survivor ID. Frozen invitations and responses are not moved, and anonymous/completion-tracked answers remain unlinked.
- `SurveyService` owns the complete identified-response, authored-survey and invitation-ledger projection, reusing `SurveyAnswerProjection`. Merge-chain reads, culture fallback, missing-definition handling, slice keys and invitation-only timestamps are unchanged. `SurveyService` retains the contributor entry point and erasure; ballot handling and result-export disclosure use their internal owners. No DI registration or public contract is added.
- When the GDPR export runs, `SurveyService` (as `IUserDataContributor`) contributes the user's **Identified** responses under `SurveyService.SurveyResponses`, plus the surveys they authored (`CreatedByUserId`, any status, Drafts included) under `SurveyService.AuthoredSurveys` — authoring is open to every approved Human, so a member's own surveys and any Board rejection note are their personal data — plus their invitation ledger under `SurveyService.SurveyInvitations`. Most responses are not Identified, so for someone who was only invited, or who answered under completion tracking, the ledger row is the only record of theirs the section holds; it carries invitation-side timestamps only (`CreatedAt`, `SentAt`, `ReminderSentAt`) and the `Started`/`Completed` flags, which say nothing about when an anonymous answer arrived.
- When Article 17 erasure runs, `EraseForUserAsync` deletes the user's `SurveyInvitation` rows and severs their Identified responses from the person (`UserId`/`InvitationId` dropped, `Anonymity` forced to `Anonymous`) — the answers themselves survive as an anonymous data point in the survey's results (Art. 17(3)(b)), which is what `ErasureDeclaration` names as partial retention for `SurveyService.SurveyResponses`. It also drops authorship on the surveys they wrote (`CreatedByUserId` to `Guid.Empty`, `RejectionNote` cleared) while the survey and its questions survive as the association's own record — partial retention for `SurveyService.AuthoredSurveys`.
- The invitation rows that same erasure deletes are exported, so `ErasureDeclaration` declares them too — full erasure, not partial retention, for `SurveyService.SurveyInvitations`.
- On an account merge, `ReassignAsync` (`IUserMerge`) moves `Survey.CreatedByUserId` from the
  eliminated account onto the survivor and stamps `UpdatedAt`. Without it the author-scoped
  index would hide the survivor's own surveys from them, and the authorization handler would
  refuse their drafts.

## Made for a work group

- **The group owns the survey, not the maker.** `OwnerKind`/`OwnerId` name the work group; `SurveysCaller` asks
  `IPermissionService.HasAsync` for `Surveys.Manage` (run: edit, submit, and export results once closed) or
  `Surveys.View` (see: preview, and read results once closed) on `Owner("Workgroup", id)`. `Manage` includes `View`. A survey made for no group belongs to its maker
  (`CreatedByUserId`). `SurveysCaller.CanAsync` is the one rule for every survey operation: the handler is an adapter over
  it, and the services read the caller themselves (no actor parameter) and enforce it, so the page, the Backdoor API and
  the service agree. Approve, reject, open, close, send invitations and ranked availability need Surveys Admin or Admin;
  export needs Surveys Admin, Admin, or running the closed survey (Board and a group's members cannot export, through
  the Backdoor API either). A refused caller gets `AccessDeniedException` (403).
- Workgroups declares the owners and holdings (members hold `Surveys.View`; coordinators hold every key). Only
  Board-registered groups (Active, Dormant) are owners. Admin and Surveys Admin hold both keys on every group.
  Until 2026-12 it was the other way round: every member ran the group's surveys and only coordinators read the
  results (Peter, 2026-12-19: "the coordinator of a work group should be able to make the survey, and then the
  members of the workgroup can view the survey"). Members read the results, names included, of every closed group
  survey, those closed before the change too (Peter, 2026-12-19, on nobodies-collective/Humans#1367).
- The wording check tells the model who reads named answers: for a group's survey, every member of the group once it
  closes (`SurveyAudienceFacts.WorkGroupReadsAfterClose`).
- Create refuses a group the maker can't run (`Surveys_Validation_MadeForNotMember`). Moving a survey to another group
  needs `Surveys.Manage` there; taking it out of its group is Surveys Admin only (`Surveys_Validation_MadeForRemove`).
- Sending stays behind Surveys Admin approval; making a survey stays open to everyone.
- `ShareResults` is set only while Draft. Shared results (`GetSharedResultsAsync`) are the Combined counts with every
  ShortText/LongText question and every choice comment dropped, and no names.
- **The end date closes a survey.** An Open survey whose `ClosesAt` has passed is Closed everywhere it is read
  (`SurveyWizardFlow.EffectiveStatus`): the index, the builder, results, sending. Closing by hand sets `ClosesAt` to now
  (keeping one that already passed); reopening clears a passed `ClosesAt`.
- Surveys never references Workgroups; it spells the kind as `SurveysPermissions.WorkgroupKind`.

## Cross-Section Dependencies

- **Permissions:** `IPermissionService` (`HasAsync`, `GetOwnersAsync`) and `IEntityNameContributor` — who runs a
  survey or reads its results, the builder's "Made for" choices and group names. Surveys declares `Surveys.Manage` and
  `Surveys.View` on the `Workgroup` owner kind (`ISectionPermissions`).

- **Audit actions:** declared on `SurveysAuditActions` (`src/Sections/Humans.Surveys/SurveysAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `SurveyCreated`, `SurveyUpdated`, `SurveyOpened`, `SurveyClosed`, `SurveyInvitesSent`, `SurveyReminderSent`, `SurveySubmittedForApproval`, `SurveyApproved`, `SurveyRejected`, `SurveyResponsesExported`.
- **Users/Identity:** `IUserService` — resolve active-member ids and `LoggedInSince`-audience ids (`UserInfo.LastSignInAt`), and creator/respondent/recipient display names + preferred languages.
- **Teams:** `ITeamService` — `Team`-audience member ids and team display data; coordinators and parent teams for the
  wording check's audience facts.
- **Auth:** `ISystemRoleService.GetActiveUserIdsInRoleAsync` — how many people (Admin, Board, Surveys Admin) read
  named answers, for the wording check.
- **LLMs:** `ILLMsService.StreamAsync` — the wording check (caller `Surveys`; listed in the LLMs caller register).
- **Governance:** `IGovernanceService.GetMembershipTierAsync` / `GetMembershipTiersAsync` — Asociado voting eligibility and the `Asociados` audience.
- **Tickets:** `ITicketService` — `TicketHolders`-audience recipient ids.
- **Shifts:** `IShiftView` — `ShiftParticipants`-audience recipient ids.
- **Users/Identity:** invitation, reminder and preview emails use `UserInfo.Email` from the same `IUserService` snapshot as the recipient name and culture; no second email-only resolution.
- **Email:** Surveys owns its two templates — `SurveysEmails` (internal) builds each `EmailMessage` from Surveys' own `Surveys_Email_*` keys in `SurveysResource`, rendered in the recipient's culture via `CultureScope`; `SurveysEmailPreviews` (`IEmailPreviewContributor`, registered in `Section.Register`) lists them at `/Email/EmailPreview`. Email supplies transport only — `IEmailService.SendAsync` (queued through the email outbox in production), plus `IEmailPreviewService` for the preview-email-to-self page (`memory/architecture/email-templates-live-in-sender.md`, peterdrier/Humans#1651).
- **Files:** `IFileStorage` — public objects under `uploads/surveys/` for Information-item images.
- **Google:** `IGoogleTranslationService` — the Translate page's machine fill pre-fills blank cultures from the default culture (Cloud Translation; dev stub returns `[xx]`-prefixed text). Fills blanks only — authored text is never overwritten.
- **Audit Log:** `IAuditLogService.LogAsync` — survey lifecycle + send/reminder events (never individual submissions).
- **Data Protection:** `IDataProtectionProvider` via `ISurveyInviteTokenProvider` and
  `SurveyPreviewTokenProvider` — time-limited, tamper-evident invitation and preview tokens with
  distinct purposes (`/Survey/Answer?t={token}`).
- **GDPR:** implements `IUserDataContributor` to export the user's Identified survey responses under `SurveyService.SurveyResponses` and the surveys they authored under `SurveyService.AuthoredSurveys` and their invitation ledger under `SurveyService.SurveyInvitations`, and to erase all three on Article 17 request (invitation deleted, response demoted to Anonymous, authorship blanked to `Guid.Empty` — see Triggers).

## Architecture

**Owning services:** `SurveyService`, `SurveyResponseService`, `SurveyResultsService`, `SurveyInvitationDelivery`
**Owned tables:** `surveys`, `survey_questions`, `survey_question_options`, `survey_invitations`, `survey_responses`, `survey_answers`
**Status:** (A) Migrated. Everything but `Section`, `SurveysResource` and `Contracts/` is `internal` (HUM0034). `Contracts/` is entirely public: the enums, the `SurveyDefinitionSnapshot` and `Contracts/SurveyReadModels.cs` DTOs, `SurveyResponsesMarkdownBuilder`, `ISurveyAnalysisRead` (the Backdoor API's read surface — see Cross-section read interface below). `Jobs/SendSurveyReminderJob.cs` is internal and is registered and contributed by this section through `ISectionJobs`.

- `SurveyService` lives in `Humans.Surveys.Services` and never imports `Microsoft.EntityFrameworkCore`. Implements `ISurveyService`, `IUserDataContributor` and `IUserMerge`. The internal `SurveyQuestionMapping` owns both persisted-question-to-authoring-input projection and prepared-input-to-question-graph construction. Editing, branching, submission validation and create/update reuse the same mappings; authored ordering, IDs and type-specific fields are preserved. The internal `SurveyDefinitionValidation` owns audience configuration, invitation-copy limits, public-slug preparation, question configuration, branching, vote-mode and frozen ranked-definition rules; public lookup reuses the same slug rules as authoring, treating invalid URLs as misses; create and update share the same ordered definition-validation chain. Authorization and persistence remain in `SurveyService`. The internal `SurveyAudience` owns the audience predicates and the shared Asociado account/tier eligibility check; previews, invitation sends and response access reuse it. Ranked availability belongs to `SurveyService`; approval and status transitions belong to `SurveyService`; invitation creation, dispatch and delivery-status reads belong to `SurveyInvitationDelivery`. The internal `SurveyAnswerProjection` shares raw-value copying and localized answer labels across respondent details, response exports and GDPR exports; unknown historical keys retain their raw-value fallback. The internal `SurveyQuestionResults` owns pure per-question counts, distributions and ranked-result preparation; `SurveyResultsService` owns response loading, scope selection, embargo and identity disclosure for results and response exports, including export audit. Both readers reuse `SurveyQuestionMapping` for ranked settings. `SurveyService` owns Information-image validation, upload preparation and best-effort cleanup for both create and update; `SurveyService` retains authorization, invokes definition validation and verifies persistence after failures. It reuses the existing file storage and logger without a DI registration or contract change. The internal `SurveyInvitationDelivery` is the single owner of audience previews, initial invitations, delivery-status reads and daily reminders. `SurveyService` sends through `ISurveyInvitations` and does not depend on Email or the audience sections directly. The existing `SurveyAudience` is scoped and shared by authoring/access checks and delivery; the reminder job uses that same `ISurveyInvitations` registration for `SendDueRemindersAsync`, without a separate public reminder contract. Invitation/reminder delivery IDs, audit actors and retry/cancellation rules are unchanged.
- `ISurveyRepository` (impl `src/Sections/Humans.Surveys/Data/SurveyRepository.cs`, `internal sealed`) is the only code path that touches the owned tables above via `DbContext`. Registered as Singleton; uses `IDbContextFactory<SurveysDbContext>` (per-section DbContext, nobodies-collective/Humans#858) for per-call scoped contexts.
- **Aggregate-local navs kept:** `Survey.Questions ↔ SurveyQuestion.Survey`, `SurveyQuestion.Options ↔ SurveyQuestionOption.Question`, `SurveyResponse.Answers ↔ SurveyAnswer.Response`. All within Survey-owned tables, so these `.Include`s are legal inside the repository.
- **Decorator decision — no caching decorator.** Admin-authored, low-traffic, per-invitee writes — not a hot bulk-read path (Issues rationale). Registered as a plain Scoped service.
- **Cross-domain navs — none.** Survey references Users/Teams by **bare `Guid` FK columns only** (`memory/architecture/no-cross-section-ef-joins.md`), with **no `[Obsolete]` navs and no cross-section EF FK constraints**. The service resolves display data via the cross-section read interfaces and returns DTOs.
- **Cross-section calls — the public interfaces this section consumes:** `IUserService`, `ITeamService`, `IGovernanceService`, `ITicketService`, `IShiftView`, `IEmailService`, `IEmailPreviewService`, `IAuditLogService`, `IGoogleTranslationService`, `IFileStorage`, `IDataProtectionProvider` (via `ISurveyInviteTokenProvider` and `SurveyPreviewTokenProvider`).
- **Architecture test** — `tests/Humans.Surveys.Tests/SurveysArchitectureTests.cs` pins the section shape. HUM0025 enforces single-owner table access; cross-section repository injection does not compile, `ISurveyRepository` being internal — a per-consumer allow-list test would only assert absence ([`no-tests-for-absences`](../../../../memory/architecture/no-tests-for-absences.md)).

### Cross-section read interface

`ISurveyAnalysisRead` (public, in `Contracts/`, implemented by `SurveyResultsService`): survey list, one survey's resolved question graph (`GetDefinitionAsync` → `SurveyDefinitionSnapshot`), the raw per-response export, and the per-question aggregates. Read-only — a survey is authored only in the admin UI, never over the API. Its consumer is `Humans.Backdoor`'s `BackdoorSurveysController` behind `/api/backdoor/surveys`. `Jobs/SendSurveyReminderJob` uses the internal `ISurveyInvitations` contract. There is deliberately **no public `ISurveyService` contract**: no other section consumes one; the internal `ISurveyService` remains — the machine API's needs are a different shape and are served by `ISurveyAnalysisRead`.

Culture keys remain case-insensitive through builder rendering and translation preparation, matching `LocalizedText`: casing never hides authored text or makes it eligible for replacement.

`SurveyService` owns blank-only translation preparation: one provider batch per target culture, preserving authored text across survey copy, questions, options, Grid rows and Information image labels/alt text. `SurveyService` keeps edit eligibility, persistence and audit; translation preparation retains caller cancellation and does not mutate the source definition.

Result drill-down, response export and GDPR response export share the section's question/prompt/option-label mapper. Choice, grid-column and ranked labels reuse the option lookup resolved once per question for the projection culture. Each caller keeps its own culture selection and payload shape. GDPR response titles, prompts, choice/ranked labels and grid labels resolve the recorded response culture first, then the survey's default culture, then any available translation, matching the answering wizard. Missing definitions preserve raw answer keys with empty prompts and fallback labels.

Markdown response tables preserve literal backslashes and pipes in question prompts, respondent names and answer cells, while collapsing line breaks to spaces. CSV cells retain their existing serialization.

CSV question headers are unique against the six metadata columns and other question headers, including case/whitespace and injection-escaping collisions. Conflicting prompts receive a short question-id suffix and, if needed, a numeric suffix. Column order and answer values are unchanged.

Response exports use the shared `DateFormattingExtensions.ToIso8601` UTC timestamp formatter across CSV, JSON and Markdown. The authoring audience-date input uses `ToInvariantDate`; blank values remain empty.

Response exports (admin CSV/JSON and Backdoor analysis) record `SurveyResponsesExported` with the requesting human, survey id and row count in the owner service. Missing surveys and embargoed open Asociado votes return no export and no disclosure audit. Privacy shaping and results authorization remain unchanged.

`SurveyService` owns admin summaries, the pending-approval queue with author enrichment, official-link selection and editable definitions; `SurveyResultsService` owns member summaries and the flattened question graph, reusing `SurveyQuestionMapping`. Admin author scoping, empty-result short-circuits, count/author lookup order and cancellation are unchanged. Responding, results and invitation delivery are their own services (`SurveyResponseService`, `SurveyResultsService`, `SurveyInvitationDelivery`). Open-status and invitation-link precedence, localized default-culture projection, branching payloads and question ordering are unchanged.

`SurveyService` owns open, close, submit-for-approval, approve-and-send and reject transitions. Author/admin guards, pending-approval exits, closed-vote reopening refusal, audience preflight, persistence/audit order and detached post-approval delivery are unchanged. It reuses `SurveyAudience` and sends through `ISurveyInvitations`.

`SurveyResponseService` owns invitation/public response entry, tracked drafts, wizard navigation, normalization and final persistence. It reuses the existing definition reader and audience policy. Its single static finalization lock coordinates draft creation, saves and final submissions across service instances; merged-participation checks, the non-correlatable public-start epoch and unlinked completion-tracked/anonymous response writes are unchanged. Individual response activity remains unaudited for privacy. Controllers reach it through `ISurveyResponses`.

The builder delegates audience validation to `SurveyService` on create and update. The controller places the returned team or cutoff error beside its form field without repeating the audience predicates.

`SurveyResponseService` supplies entry answerability, fixed anonymity and public refusal reasons on its context results. It also resolves the visible wizard page and page list without writing response data. Page rendering and wizard posts share the same service-owned answer-window and Asociado-eligibility gate; the controller only renders the result and saves any returned page change to the session. New and resumed sessions select their first visible page when the redirected page renders.
