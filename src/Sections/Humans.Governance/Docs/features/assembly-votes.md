<!-- freshness:triggers
  src/Sections/Humans.Governance/**
  src/Sections/Humans.Governance.Contracts/**
-->
<!-- freshness:flag-on-change
  Vote lifecycle (Draft → Open → Closed/Cancelled), roster snapshot at open, embargo + audited peek, recorded-ballot model with append-only history, ranked-pairs counting and the agenda chain — review when the AssemblyVote entities, services, or controllers change.
-->

# Assembly Votes

**Status: implemented** (peterdrier/Humans#1649). Signed off by Peter 2026-09-10; the decisions at the end of this document are the contract. Section invariants: [`../Governance.md`](../Governance.md).

Binding votes of the association (Asociados voting on motions during or around a General Assembly), with optional indicative participation by the wider community. This is the remaining scope of nobodies-collective/Humans#86 after nobodies-collective/Humans#1157 shipped the Surveys ranked-choice feature.

Not to be confused with **Board voting** ([board-voting.md](board-voting.md)), which is the Board's internal vote on a tier application, nor with the Surveys **Asociado vote** mode ([../../../Humans.Surveys/Docs/features/ranked-choice-voting.md](../../../Humans.Surveys/Docs/features/ranked-choice-voting.md)), which is a secret ballot. See [Why not Surveys](#why-not-surveys).

## Business context

The association adopts agreements by vote of its Asociados in the General Assembly. The statutes (Art. 8.2) allow electronic or remote voting for adopting agreements provided the member's identity and the validity of the vote are guaranteed, and (Art. 10.7) allow votes cast before the session to be counted with those cast during it. Today those votes happen outside Humans. Humans already knows who the current Asociados are, so it is the natural place to run the vote, notify the electorate, record every ballot, and hand the Secretary the numbers the minutes (acta) require.

Two things distinguish this from a survey: the vote is **binding and part of the permanent record**, and each ballot is **attributable, auditable, and changeable until close**. The design below is a *recorded vote under embargo*, not a secret ballot.

### Legal frame (checked 2026-09-10, not legal advice)

Sources: Ley Orgánica 1/2002 reguladora del Derecho de Asociación; the association's statutes, Spanish original at `nobodies-collective/legal/Estatutos/ESTATUTOS NOBODIES.md` (also published at `/Legal` in Humans). The Reglamento de Régimen Interno the statutes mention (Art. 7.7, Art. 11.2) does not exist in that repo yet.

| Question | Answer | Consequence for the design |
|---|---|---|
| Who may vote? | Statutes Art. 22 grant vote to Asociados; Art. 24 says Colaboradores are not members and may not vote; volunteers are not addressed. Board members are elected from the membership (Art. 11) and are de facto Asociados. | Asociados and Board members cast **official** ballots. Colaborador / community ballots are **indicative** and are never counted in the official result. |
| Is remote / electronic voting allowed? | Statutes Art. 8.2: yes, "salvo que la mayoría de los asistentes manifieste expresamente su oposición", provided identity and vote validity are guaranteed. Art. 10.7: advance votes count with session votes. | Voter identity comes from the Humans login; every ballot is tied to a user and its history is kept. The Assembly can still reject the system on the day, so the Admin **stop** must exist and be cheap. |
| Majority? | Statutes Art. 10.2: simple majority (more for than against). Art. 10.4: statute changes need at least half the Asociados attending and 2/3 of those present in favour. Art. 10.5 / Art. 33: dissolution and disposal of assets have their own threshold. LO 1/2002 Art. 12.d adds Board remuneration to the qualified list. | Per-vote `RequiredMajority` (Simple / TwoThirds). Abstentions are neither for nor against. The attendance condition in Art. 10.4 is a quorum matter (below), not computed here. |
| Ties? | Statutes Art. 10.2: on a tie between opposing options, and only then, the President of the Board (or whoever chairs the Assembly) may cast a deciding vote. Not applicable to Board elections (Art. 11.2). | The system never breaks a tie. A YesNo tie prints the Art. 10.2 rule; the Secretary records the President's casting vote, if used, in the acta. An election reports its tied seats and never prints Art. 10.2. |
| Quorum? | Statutes Art. 9.1: half plus one of members on first call; any number on second call. Quorum is a property of the **assembly's attendance**, not of the ballot. | Humans reports turnout against the roster; it does **not** decide quorum. The Secretary does, in the acta. |
| What must the minutes contain? | Statutes Art. 8.6: summary of deliberations, text of adopted agreements, **numerical** voting results, attendee list. | The results page and export give the numbers and the adopted text. Names per ballot are not required by the statutes. |
| Secret or nominal? | Neither the law nor the statutes require either; the word "secreto" does not appear in the statutes. Spanish doctrine treats the voting method as a matter for the association's internal rules. Board elections follow a method the Reglamento de Régimen Interno is to define (Art. 11.2), and that document has not been written. | The choice is policy. This feature is nominal (recorded). If a secret ballot is ever required for a given decision (Board elections may end up there), that vote runs on the Surveys Asociado-vote mode instead. |
| Publish who voted what? | Not required. Not forbidden. A member's vote is personal data under GDPR; the association needs a basis (legitimate interest in the integrity of its decisions covers Board/Secretary access; publishing to all members is a further disclosure). | Default: after close, every member sees the numbers, roster members also see their **own** ballot; Board and Admin see every ballot (audited). Per-vote `BallotDisclosure` (default off) can additionally show names to all roster members if the Board decides so for that vote. Never beyond the roster. |
| Proxy / delegated vote? | Statutes Art. 10.3: allowed, both parties notify the Board 24h before. | Out of scope for v1. Delegated votes are recorded by the Secretary in the acta, outside Humans. |
| Notice period? | Statutes Art. 8.4: 15 days, by email to all Asociados. | The convocatoria is not this feature. The vote-open email is a ballot notification, not the legal notice. |

## User stories

### US-V1: Board creates a vote

**As a** Board member **I want to** draft a vote with its official text, options and closing time **so that** it is ready to open at the assembly.

- Fields: title and official text per culture (Markdown, sanitized; the text may be empty on an agenda election), a required `OfficialCulture` whose text is the binding one (others are labelled as translations), optional information link, `Kind` (YesNo or RankedChoice), options for RankedChoice (stable key + per-culture label, authored order, optional member and link) and `Seats` (how many it elects; blank means one), `RequiredMajority`, `IndicativeAudience` (None / Colaboradores / AllMembers), `BallotDisclosure`, `ClosesAt` (Instant, shown in the org time zone), optional `AssemblyDate` (LocalDate, for the acta), and optionally a General Assembly plus agenda position — then `AssemblyDate` follows the assembly's start in the org zone and `ClosesAt` becomes the start plus 7 days, a backstop never shown or mailed (see [`general-assembly.md`](general-assembly.md)). Added from an assembly, the form is reduced to an agenda item.
- YesNo votes have fixed options Yes / No / Abstain. RankedChoice votes open with at least two authored options and an Abstain flag on the ballot; a ranked draft may be saved with none (an election before the candidates are known), and Open refuses it until it has two.
- The Edit page of a ranked draft on an assembly lists "Also standing in <other ranked item> (earlier / later in the chain): names" for every option key it shares with another item, so a mistyped key (which would make the same person two people to the chain) shows before Open. A blank or shared agenda order reads "order unclear".
- A ranked item on an assembly may not be created, edited or opened into a place before a ranked item of that assembly that is already Open or Closed: that item's result is published, and an earlier item would change who it elects. Open also refuses a ranked item whose agenda order is blank or shared with another ranked item of its assembly, so the chain never depends on creation time, and while an earlier ranked item of its assembly is still Draft (the message names it; a Cancelled one does not block), so no draft is stranded behind a later open item. Each refusal has its own message.
- Draft is editable and deletable. Opening locks everything except `ClosesAt`.
- Creating, editing and deleting a draft each write an audit entry (`AssemblyVoteDrafted`, `AssemblyVoteDraftEdited`, `AssemblyVoteDraftDeleted`).
- A draft is rejected unless every posted enum (`Kind`, `RequiredMajority`, `IndicativeAudience`, `BallotDisclosure`) is a defined value, and a ballot POST that carries no choice at all is rejected rather than read as the enum's zero value.
- **Save & translate blanks** machine-fills the cultures the author left empty from the vote's `OfficialCulture`, via `IGoogleTranslationService` (the same assist Surveys authoring uses). Blanks only — authored text in any culture is never overwritten — and draft-only, because translating a motion the electorate is already reading would change what some members see mid-vote. The official-culture text stays the binding one; the fills are an authoring aid the Board reviews before opening. The write is refused when the draft was edited while the translations were being fetched — the round-trip is long enough for the Board to rewrite the motion, and a draft edited into a draft would otherwise be overwritten by the translator's older snapshot.

### US-V2: Admin opens the vote

**As an** Admin **I want to** open a draft vote **so that** the electorate is notified and can vote.

Admin-only for the first votes because they are live tests; once the process has run once or twice, opening moves to `BoardOrAdmin` (a policy constant change, no redesign).

- Opening snapshots the **roster**: every current Asociado and every active Board role holder (official, one row per person, Board members are de facto Asociados whatever their recorded membership tier says) plus the indicative audience (Colaboradores and/or all active Volunteers) as of that instant. The roster is the legal record of who was entitled to vote and the denominator for turnout. It never changes afterwards; members approved, expired, suspended or erased during the vote keep or lose nothing on the roster, only their ability to log in.
- Each roster member is emailed in their preferred language with the title, the closing time, whether their ballot is official or indicative, and a link to the ballot page. Category `System` (operational, never marketing). An agenda item sends no such email: its electorate gets one email per assembly from Open voting (see [`general-assembly.md`](general-assembly.md)).
- Audit entry `AssemblyVoteOpened` with roster counts.

### US-V3: Member casts and changes a ballot

**As a** roster member **I want to** cast my ballot from my phone, see what I recorded, and change it until the vote closes.

- The ballot page works at phone width without JavaScript: large Yes / No / Abstain buttons; for RankedChoice a rank `<select>` per option (1..N, blanks allowed, no duplicate ranks), the same select-per-row pattern Surveys uses in `_SurveyQuestions.cshtml`. Partial rankings are valid; the help line says that ranking someone is a vote for them and leaving someone out a vote against them.
- Once the member has a ballot on an agenda item, the ballot card links to the next published (non-draft) item of the same assembly.
- With scripts on, the RankedChoice selects are hidden behind a tap-to-rank card list, built from the selects' current values on every `pageshow` (so back and reload restore it). The help line says to add everyone you would accept, best first, and that anyone left out gets a vote against. "Your order (votes for)" lists the ranked cards, each with up, down and Remove buttons and a drag handle; "Left out (votes against)" lists the unranked ones in authored order, and tapping one adds it to the end of the order. A plain sentence restates the whole order and who you are voting against, changes are announced to screen readers, and Abstain greys out the cards without losing the order. The cards write ranks 1..n back into the selects on every change and on submit, so the posted form and server validation are unchanged. The duplicate-rank rule applies to a ranked submission only: the form posts its selectors whichever radio is chosen, so an Abstain is recorded as asked and the ranking it carries is dropped, not validated.
- Binding errors on an active ranked submission redisplay the invalid-ballot message before any ballot, ballot-history or ballot-audit write; malformed ranks cannot become intentional blanks. Missing posted option keys are skipped on redisplay, and both malformed and duplicate-rank redisplays retain the non-roster refusal. An Abstain ignores inactive rank fields and their binding errors.
- Submitting shows the recorded ballot, its revision number and timestamp. Every cast or change appends a history row and writes an audit entry (`AssemblyBallotCast` / `AssemblyBallotChanged`) that names the voter and vote but **not the choice**.
- The page shows the member's own ballot history (each revision with its timestamp and content) and the live participation stats (US-V5).
- A ballot from an indicative voter is visibly labelled "indicative, not counted in the official result" on the page, in the confirmation and in the email.
- Every logged-in member sees every vote, Open or Closed, in the list and can open its page: title, official text, link, closing time and the participation stats (US-V5). Only roster members get the ballot form; everyone else sees a "you are not on the roster for this vote" note in its place. Ballot POSTs from non-roster members are rejected.

### US-V4: The vote closes

**As the** association **I want** the vote to close at the announced time or when the Admin stops it **so that** results are fixed and cannot change.

- Closes automatically at `ClosesAt` (a recurring job every minute is unnecessary: the service treats `now >= ClosesAt` as closed on every read and write, and an hourly job stamps `ClosedAt` and writes the audit entry for votes that lapsed without a request). Before `ClosedAt` is stamped, any request that observes `now >= ClosesAt` stamps it first.
- **Stop** (AdminOnly, one click plus confirm) sets `ClosedAt = now`, `ClosedByUserId`, audit `AssemblyVoteStopped`. Ballots after `ClosedAt` are rejected.
- **Extend** (AdminOnly) moves `ClosesAt` later while Open, audited with old and new values. Shortening is not offered; use Stop.
- **Cancel** (AdminOnly) while Open: terminal, ballots retained, no result computed, roster notified by email, audit `AssemblyVoteCancelled` with a required reason. This is the "the Assembly refused electronic voting" exit (statutes Art. 8.2).
- Closed and Cancelled are terminal, enforced at the write and not just at the read: every write to a vote row takes that row's lock and applies only while the row is still in the state its caller read. A stop, cancel or extend built from an Open read is refused once anything else has closed the vote — including a second stop, which is how two admins clicking at once produce one close, one audit entry and one notification. An automatic close is refused as well when an Extend has pushed the deadline past the one it read, and an extension is refused when the persisted deadline is already later than the one it carries — two admins extending at once both validate against the deadline they read, and the shorter one must not take the electorate's deadline back. A stop or cancel built from the pre-extension deadline still goes through — it is a legitimate terminal write — but keeps the locked row's later deadline, so the record never shows a deadline the extension superseded. Deleting or opening applies only while the row is still Draft, and opening — like a translation pre-fill — is refused outright when the draft was edited since the write was built, because the electorate is computed from the draft and then frozen. The caller reports the refusal as `WrongState`. A closed vote can never reopen; to redo, create a new vote.
- On close the closed status is persisted **first** and the result computed and stored (`ResultJson`) **second**: a ballot write takes the vote row's lock and re-reads it, so a submission that arrives while the count is running is refused rather than accepted into a tally that has already been taken. A close interrupted after the status write is finished by the next read — result, notification and audit entry, not just the result — and by the hourly sweep, so an interrupted close is never waiting on somebody to open that one vote. The takeover waits five minutes and then claims the row, because a close that committed its status moments ago is running rather than interrupted: without both, a read landing inside a live close would duplicate its audit entry and its notification. The result is computed once and stored, so it is stable even if counting code changes later. There is no recompute: the close path is the only writer of `ResultJson`, and it refuses a vote that already has one.

### US-V5: Everyone sees participation, nobody sees the tally

**As a** member **I want to** see how the vote is going without seeing how it is going.

While Open, the vote page shows to every logged-in member: roster size (official / indicative), ballots cast (official / indicative, "56 of 112 have voted"), turnout %, number of ballots changed at least once, total revisions, time of the last ballot, closing time. Nothing derived from ballot content is available anywhere: no per-option counts, no pair counts, no export, no Backdoor read.

### US-V6: Admin peeks, and it shows

**As an** Admin **I want to** see the live tally in an emergency **so that** I can make a call at the assembly, and **as a** member **I want to** know when that happened.

- `Peek` (AdminOnly) renders the current tally exactly as the results page would. Every peek writes audit `AssemblyVotePeeked` and a `governance_assembly_vote_peeks` row (who, when), and only while the vote is still accepting ballots — Open *and* before the announced deadline, tested under the row lock against the peek's own instant. A vote that closes mid-request, or whose deadline passes, makes it an ordinary results read, and the peek list published on that page must not accuse an Admin of an early look.
- The results page after close lists every peek (who, when). Members can see whether anyone looked early.

### US-V7: Results

**As a** member **I want to** see the outcome and the counting steps.

Closed results are visible to every logged-in member, roster or not; Volunteers who could not vote still see what the association decided.

- YesNo: for / against / abstain counts, turnout, `RequiredMajority`, and the verdict (Passed / Failed / Tie). A tie is not resolved by the system: the page states that under statutes Art. 10.2 the President's casting vote decides and the Secretary records it in the acta. That notice is printed for the official block only — Art. 10.2 attaches to the binding result, and an advisory tie has no casting vote to record. Official and indicative tallies are shown as two separate blocks, indicative clearly marked.
- RankedChoice: the seats, who is elected, anyone left out because an earlier agenda item elected them or for lacking a majority, and any tied or vacant seats; then a collapsed **How this was counted** part that walks the count: the rules in plain words, ballots cast and abstained, for and against per candidate, every pair ("Ana over Ben: 80 to 50", level pairs shown as level), and per seat the pair wins in the order taken, each kept or skipped, and who takes the seat. All of it is rendered from the structural steps `Elect` returns, in the viewer's culture; no prose is stored. See [Ranked pairs](#ranked-pairs).
- Abstain ballots count toward turnout and are shown, and rank nobody.
- Results stored by the former instant-runoff count keep rendering their rounds table and winner.
- The results page includes the official text — headed "as adopted" only when the official verdict of a motion is Passed, since a failed or tied motion adopted nothing (an election is always "voted on") — and an **acta block**: a plain-text summary (title, assembly date, roster size, ballots, result per option — named by its authored label in the vote's official culture, never its storage key — verdict, method, closing time in the org time zone like every other closing time the electorate saw, who closed it) the Secretary pastes into the minutes. A CSV of the tallies is downloadable: YesNo counts, or a ranked vote's for-and-against table and pair table followed by the outcome and the seat-by-seat steps in the page's sentences (an old instant-runoff result keeps its rounds, an eliminated option blank in later rounds). No PDF.
- Individual ballots after close: Board and Admin can list every ballot (name, current choice, revision count) at `/Governance/Votes/Admin/{id}/Ballots`; each view writes audit `AssemblyBallotsViewed`. If `BallotDisclosure = RosterSeesNames` (default off), the same list (without history) is on the results page for roster members only; other members still see numbers only.

### US-V8: The Board can see what happened

Every state change and every ballot event is in the audit log (crosscut). Automation (auto-close, emails) leaves entries under the job actor: the lapse close writes `AssemblyVoteClosed`, each T-24h reminder batch writes `AssemblyVoteRemindersSent` with the number actually delivered, and a retried opening email writes `AssemblyVoteOpened` with the number of members the first send missed — the Admin's own open entry is about their transition and cannot show that the job reached members hours later. Eligibility is re-read per recipient as the batch goes out — the roster row's ballot, the vote's own status and its current deadline — so a member who voted while the batch was running is skipped from that point on, and a stop, cancel or extend mid-batch ends it instead of mailing the rest a deadline the vote no longer has (an extended vote is reminded again once the new deadline comes into range). The read and the send are two steps with no transaction across Governance and Email, so a ballot cast in between still gets the reminder; the link lands on a page showing the ballot, and closing that window would mean a transaction spanning two sections, which nothing here has.

The hourly sweep reports recipient delivery failures after attempting the remaining opening-email retries and reminders and finishing its lapse/recovery work. Successful sends remain stamped and audited; failed recipients retry with the same delivery identity. Initial opening notices stay best effort after the state transition, and requested cancellation propagates.

## Why not Surveys

Daniel's Surveys section already carries an **Asociado vote** mode with ranked-choice counting (nobodies-collective/Humans#1151, nobodies-collective/Humans#1157, peterdrier/Humans#1585). It was the right tool for the 2027 event-date decision and stays. It is the wrong base for binding association votes, for reasons that are structural, not cosmetic:

1. **Opposite privacy contract.** Surveys' load-bearing invariant is *unlinkability*: Asociado ballots store no `UserId`, no completion timestamp, and "individual response submissions cannot be audit-logged". Binding votes require the reverse: every ballot attributable, every change audited, the member able to see their own history, and the Board able to inspect ballots after close. You cannot hold "never link" and "always link and audit" as invariants of one section; whichever branch is the exception becomes an untested path through the other's privacy guarantees.
2. **Changeable ballots.** Surveys' CompletionTracked tier cannot resume or amend because there is no link to resume from. Statutes-compliant remote voting during a live assembly needs "change your vote until the chair closes it".
3. **A different lifecycle.** A survey is Draft/Open/Closed with an audience diff and reminders. A binding vote has a roster snapshot at open, an admin stop, extend, cancel-with-reason, a stored immutable result, peeks that are themselves public, and a permanent-record export. None of that has a home in a questionnaire engine's state machine.
4. **Different counting needs.** Surveys' Ranked Pairs carries equal ranks and rejection tiers. Assembly elections need seats, a chain along the agenda, tied seats reported and never resolved, and a breakdown a member can check by hand. Governance keeps its own small pure copy of the pairs count (`AssemblyVoteCounting`) and never references Surveys.
5. **Ownership.** Eligibility, tiers, terms and the Asociado roster are Governance's data. A Surveys vote checks eligibility through `IUserService` at each request; a binding vote needs a frozen roster derived from Governance's own tables, which Surveys cannot own without reaching across the boundary.
6. **Scale of the thing.** A binding vote is one question. Surveys brings pages, branching, grids, three anonymity tiers, invite tokens, public slugs, and translation tooling. The Governance implementation is a service, a repository and a handful of mobile pages.

What *is* reusable from Surveys: the select-per-option ranked ballot markup (`Views/Shared/_SurveyQuestions.cshtml`, `.survey-ranked-choice`) and the sanitized-Markdown renderer. The renderer is already shared; the ballot markup is view code, so a copy in Governance is fine (implementer's call).

## Data model

All tables in `GovernanceDbContext`, prefix `governance_assembly_`.

### AssemblyVote

**Table:** `governance_assembly_votes`

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| Title | jsonb culture → text | max 200 chars per culture: it is copied into the email subject and the notification title, both bounded columns written after an irreversible transition |
| OfficialText | jsonb culture → text | Markdown; rendered through the shared sanitizer |
| OfficialCulture | string(10) | the culture whose text is binding; others are translations |
| InfoUrl | string? (2000) | Optional absolute HTTP(S) link, trimmed on save. Unsafe stored legacy values are omitted from member detail but remain editable. |
| Kind | AssemblyVoteKind | string-converted: YesNo / RankedChoice |
| Seats | int? | RankedChoice only: how many people it elects; null means one. Immutable once Open. Nullable so the column could be added to the existing table |
| RequiredMajority | RequiredMajority | string-converted: Simple / TwoThirds |
| IndicativeAudience | IndicativeAudience | string-converted: None / Colaboradores / AllMembers |
| BallotDisclosure | BallotDisclosure | string-converted: BoardOnly / RosterSeesNames |
| Status | AssemblyVoteStatus | string-converted: Draft / Open / Closed / Cancelled |
| AssemblyDate | LocalDate? | for the acta |
| ClosesAt | Instant | announced close; extendable while Open |
| OpenedAt / OpenedByUserId | Instant? / Guid? | |
| ClosedAt / ClosedByUserId | Instant? / Guid? | `ClosedByUserId` null when auto-closed |
| CancelReason | string? (4000) | |
| ResultJson | jsonb? | the stored result computed at close (`AssemblyVoteResult`) |
| CreatedByUserId / CreatedAt / UpdatedAt | Guid / Instant / Instant | |

**Indexes:** `Status`; `(Status, ClosesAt)` for the lapse sweep.

### AssemblyVoteOption

**Table:** `governance_assembly_vote_options` (aggregate-local, Cascade). RankedChoice only.

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| VoteId | Guid | FK |
| Order | int | authored order: the ballot and results order. Never a tie-break |
| Key | string(100) | stable key stored in ballots; length and uniqueness within the vote are service validation, never a DB unique index (`unique-constraints-ids-only`) |
| Label | jsonb culture → text | |
| UserId | Guid? | optional: the member an election candidate is. Display only (hover card); no FK, users belong to another section. Nulled by Art. 17 erasure, label kept |

### AssemblyVoteRoster

**Table:** `governance_assembly_vote_roster_entries`. Membership written once at open; afterwards only the `NotifiedAt` / `ReminderSentAt` delivery stamps change (`ReminderSentAt` is cleared on extension), plus the erasure tombstone.

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| VoteId | Guid | FK |
| UserId | Guid? | bare FK → User, no nav; null after Art. 17 erasure |
| Tier | MembershipTier | tier at open, from active approved terms (Board role holders recorded as Asociado, Volunteers-team members as Volunteer) |
| IsBoardMember | bool | held the Board role at open |
| IsOfficial | bool | Asociado or Board member at open |
| NotifiedAt | Instant? | open email queued |
| ReminderSentAt | Instant? | T-24h reminder queued for the current deadline; idempotency anchor, cleared by an extension |

**Index:** unique `(VoteId, UserId)` filtered to non-null.

### AssemblyBallot

**Table:** `governance_assembly_ballots`. The member's current standing ballot.

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| VoteId | Guid | FK |
| RosterId | Guid | FK → roster row (intra-section) |
| Choice | AssemblyBallotChoice | string-converted: Yes / No / Abstain / Ranked |
| Ranking | jsonb string[]? | ordered option keys, RankedChoice only |
| Revision | int | 1 on first cast, +1 per change |
| CastAt | Instant | first cast |
| UpdatedAt | Instant | last change |

**Index:** unique `(VoteId, RosterId)`.

### AssemblyBallotHistory

**Table:** `governance_assembly_ballot_history`. Append-only (repository exposes Add and Get only, design-rules.md, *Append-only entities*).

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| BallotId | Guid | FK |
| Revision | int | |
| Choice / Ranking | as above | the content recorded at this revision |
| RecordedAt | Instant | |

### AssemblyVotePeek

**Table:** `governance_assembly_vote_peeks`. Append-only.

| Property | Type | Notes |
|---|---|---|
| Id | Guid | PK |
| VoteId | Guid | FK |
| AdminUserId | Guid | bare FK, no nav |
| PeekedAt | Instant | |

### Stored result

`ResultJson` holds an `AssemblyVoteResult` record: per-audience (official, indicative) tallies; for YesNo the for/against/abstain counts and verdict; for RankedChoice (method `RankedPairs`) the pair counts (`{ first, second, preferFirst, preferSecond }` for every pair of options), each option's for and against (`{ key, for, against }`) and the abstentions. Winners are never stored: they depend on the earlier items of the assembly and are worked out on every read. The stored verdict of a ranked result is the vote counted on its own (`Tie` if any seat is tied, else `Failed` if nobody is elected, else `Passed`) and no page reads it. Pair and for/against counts are fixed at close; winners are worked out from them on every read, so a change to the counting code changes who a stored result names. Results stored before ranked pairs keep their rounds, notes and winner (method `InstantRunoff`) and still deserialize: the change was additive. Turnout numbers and the peek list are derived at render time from the tables, not stored.

### Ranked pairs

`AssemblyVoteCounting` (pure, Governance's own; Surveys is never referenced):

1. Ranking someone is a vote for them, leaving them off a vote against them; an Abstain ballot is neither. A ballot puts everyone it ranks above everyone it leaves out; people left out are level with each other. At close, `CountSupport` stores each option's for and against (`CandidateSupport`) and `CountPairs` one `PairCount` per pair of options; that is all a closed ranked vote stores.
2. `Elect(pairs, support, options, seats, excluded)` first removes the excluded keys (elected in an earlier chain item), then everyone without strictly more for than against (statutes Art. 11.2: an office needs a simple majority, and there is no casting vote; level is not enough). If no more people are left than seats, all of them are elected and every seat left over is **vacant**. A vacant seat is not a tie.
3. Per seat: sort the pair wins by margin, then by winning votes; keep them in that order, skipping any that would close a cycle with the ones kept. The person nobody beats in the kept set takes the seat; remove them and repeat.
4. A seat needs a tie-break when more than one person is unbeaten, or when a group of equally strong wins contains a skipped one (another order among them could keep different wins). The count first runs under authored order only to find whether that happens. If it does, with up to 8 candidates (`MaxEveryOrderCandidates`) the whole seat loop is rerun under every order of the candidates as tie-break: someone is elected only if elected under every order, and the seats left over are tied between those elected under some order. Above 8 candidates, the seats from the first one needing a tie-break are tied among everyone left. The system never picks.
5. `Elect` returns its steps (who lacked a majority, each seat's wins in order, kept or skipped, level-in-strength marks, who is unbeaten), how many orders it ran and the vacant seats; the page, CSV and acta render these, never a recount of their own. A seat that needed a tie-break shows its kept and skipped list in ballot order, one of the orders counted, and says so; the seats after it are not listed step by step, and a sentence points to the outcome for them. The page's breakdown lists for and against per candidate first, then who was left out and why, then the pairs and the seat steps.

**The chain.** `ElectInChain` runs the RankedChoice items of one General Assembly in agenda order (Cancelled skipped). Each earlier item's winners are excluded from the later ones (same option key = same person). An earlier item that is Open, Draft or has no stored result makes the later one show its pairs and "waiting for <item>", naming nobody. An earlier tied seat splits the outcome into one branch per distinct joint outcome the tie-break orders produce ("If Ana takes the tied seat in Secretary: …"); above 8 candidates, where the orders are not counted, one branch per choice among the tied. Official and indicative audiences each run their own chain; an earlier item without an indicative result feeds its official winners into the indicative chain. An old instant-runoff earlier item excludes its stored winner only. A ranked vote outside an assembly has no chain. An option may be linked to a member for display; the chain never reads the link, so Open refuses an item whose links contradict the keys across its assembly's ranked items: one member under two keys, or one key linked to two members.

### Enums

| Enum | Values |
|---|---|
| AssemblyVoteKind | YesNo, RankedChoice |
| AssemblyVoteStatus | Draft, Open, Closed, Cancelled |
| RequiredMajority | Simple, TwoThirds |
| IndicativeAudience | None, Colaboradores, AllMembers |
| BallotDisclosure | BoardOnly, RosterSeesNames |
| AssemblyBallotChoice | Yes, No, Abstain, Ranked |

Culture → text dictionaries: Governance owns its own `internal` value object (same shape as Surveys' `LocalizedText`: culture → text, jsonb). Decided 2026-09-10: not shared with Surveys, no promotion to Base.

## Workflow

```
Draft ──open (Admin)──▶ Open ──ClosesAt reached / Stop (Admin)──▶ Closed
  │                      │
  └─delete (Board)       └─cancel (Admin, reason)──▶ Cancelled
```

- Draft: Board/Admin edit or delete. No roster, no ballots, and absent from the vote pages; members read its text only as an item on an announced General Assembly agenda, read-only.
- Open: roster frozen, content locked, ballots accepted from roster members, `ClosesAt` extendable, stats visible, tally embargoed except audited peek.
- Closed: result computed and stored once; ballots read-only; results visible per `BallotDisclosure`.
- Cancelled: ballots retained for the record, no result, roster emailed. Not disclosable — the Board's per-ballot list is for Closed votes only. The results page 404s for a cancelled vote (results exist only for a Closed vote with a stored result); the cancellation and its reason are shown on the vote's own page.

## Routing

All member-facing routes are localized (all supported cultures). Admin routes are exempt.

| Route | Policy | Purpose |
|---|---|---|
| `GET /Governance/Votes` | authenticated | every opened vote (drafts excluded), Open first |
| `GET /Governance/Votes/{id}` | authenticated | text, link, stats for everyone; ballot form + own history for roster members (mobile-first) |
| `POST /Governance/Votes/{id}/Ballot` | roster member, vote Open | cast or change |
| `GET /Governance/Votes/{id}/Results` | any authenticated member, vote Closed | results, ranked outcome and count breakdown, acta block, peek list; own ballot for roster members; names only per `BallotDisclosure` |
| `GET /Governance/Votes/{id}/Results.csv` | same as results | tallies / pair table and count steps export |
| `GET /Governance/Votes/Admin` | BoardOrAdmin | all votes, all states |
| `GET/POST /Governance/Votes/Admin/Create`, `.../Admin/{id}/Edit` | BoardOrAdmin | draft authoring |
| `POST /Governance/Votes/Admin/{id}/Delete` | BoardOrAdmin | draft only |
| `POST /Governance/Votes/Admin/{id}/Open` | AdminOnly (BoardOrAdmin later) | snapshot roster, email, audit |
| `POST /Governance/Votes/Admin/{id}/Stop` | AdminOnly | close now |
| `POST /Governance/Votes/Admin/{id}/Extend` | AdminOnly | later `ClosesAt` |
| `POST /Governance/Votes/Admin/{id}/Cancel` | AdminOnly | with reason |
| `GET /Governance/Votes/Admin/{id}/Peek` | AdminOnly | live tally, audited |
| `GET /Governance/Votes/Admin/{id}/Ballots` | BoardOrAdmin, vote Closed | per-member ballots, audited |

Navigation: no top-nav entry; `/Governance` lists open votes in its "Needs a decision" card. An open vote adds a `ThingsToDo` entry ("Cast your vote", done when a ballot exists) and a member-dashboard card via the existing Governance seams (`ISectionThingsToDo`, `ISectionMemberDashboard`); admin entry under Governance in `ISectionAdminNav`.

## Actors & roles

| Actor | Can | Cannot |
|---|---|---|
| Roster member (official) | see the vote, cast/change until close, see own history, see stats, see results after close | see others' ballots unless `RosterSeesNames`; see tally before close |
| Roster member (indicative) | same, ballot labelled indicative | count in the official result |
| Non-roster member | see every vote, its text and live stats, and closed results (numbers only) | cast a ballot; see any individual ballot |
| Board | draft, edit, delete drafts, see all votes and stats, see every ballot after close (audited) | open, stop, extend, cancel, peek |
| Admin | everything Board can, plus open, stop, extend, cancel, peek | see the tally before close without an audit trail |
| Automation (lapse job) | close a lapsed vote and audit it, send the T-24h reminder and audit the batch | anything else |

Board members are de facto Asociados: they are on the official roster whether or not their recorded membership tier says Asociado, with one ballot like anyone else.

## Invariants

- Only roster rows with `IsOfficial = true` contribute to the official result; indicative ballots are tallied separately and never merged.
- The roster is written exactly once, at open, from Governance's own `governance_applications` (active Approved Asociado / Colaborador terms), the active Board role holders via `ISystemRoleService.GetActiveUserIdsInRoleAsync` (official), and the Volunteers team for `AllMembers`; it is never recomputed. A person appearing in more than one source gets one row, official if any source is official.
- A ballot can be cast or changed only while `Status = Open` and `now < ClosesAt`, by the roster member it belongs to. One ballot per roster row; changes bump `Revision` and append history; nothing is ever deleted.
- List ordering is presentation-owned: member list Open-first then latest closing, admin list latest closing, member task entries latest closing.
- Content (`Title`, `OfficialText`, options, `Kind`, `RequiredMajority`, audiences, disclosure) is immutable once Open.
- No read path returns per-option counts, rankings, or any ballot content for an Open vote except `Peek`, and `Peek` always writes its audit entry and peek row in the same unit of work as the read.
- The audit entry for a ballot event names actor and vote, never the choice. The choice lives only in `governance_assembly_ballots` / `governance_assembly_ballot_history`.
- The result is computed once, at close, and stored; the results page renders the stored result.
- Closed and Cancelled are terminal, enforced at the write and not just at the read: every write to a vote row takes that row's lock and applies only while the row is still in the state its caller read. A stop, cancel or extend built from an Open read is refused once anything else has closed the vote — including a second stop, which is how two admins clicking at once produce one close, one audit entry and one notification. An automatic close is refused as well when an Extend has pushed the deadline past the one it read, and an extension is refused when the persisted deadline is already later than the one it carries — two admins extending at once both validate against the deadline they read, and the shorter one must not take the electorate's deadline back. A stop or cancel built from the pre-extension deadline still goes through — it is a legitimate terminal write — but keeps the locked row's later deadline, so the record never shows a deadline the extension superseded. Deleting or opening applies only while the row is still Draft, and opening — like a translation pre-fill — is refused outright when the draft was edited since the write was built, because the electorate is computed from the draft and then frozen. The caller reports the refusal as `WrongState`.
- A vote whose `ClosesAt` has passed is Closed for every purpose, whether or not the lapse job has run yet.
- YesNo verdict: Simple passes when `Yes > No`, fails when `Yes < No`, and is `Tie` when equal; TwoThirds passes when `Yes >= ceil(2/3 × (Yes + No))`. Abstain is excluded from both. The system never applies the President's casting vote.
- `TwoThirds` is a YesNo threshold only. A RankedChoice draft carrying it is rejected: ranked pairs has no defined 2/3 rule, and accepting the pair would store an acta claiming a threshold the count never applied. The statutes' qualified majorities are asked as YesNo questions; a ranked vote is an election.

## Negative access rules

- Non-roster users **cannot** cast or change a ballot, and **cannot** see any individual ballot.
- Board **cannot** open, stop, extend, cancel or peek (AdminOnly).
- Nobody **cannot**-bypass the embargo: no export, no Backdoor endpoint, no Debug page returns ballot content for an Open vote.
- Indicative ballots **cannot** appear in the official tally, the acta block, or the verdict.
- Nothing **cannot** reopen a Closed or Cancelled vote.
- The lapse job **cannot** touch a repository directly; it calls the service like every other job in this section.

## Triggers

- **Open:** roster snapshot — the deadline is checked again once the roster is built, since building it reads across other sections and a vote that opens already lapsed is open for no time at all; one in-app notification to the roster via `INotificationEmitter.SendAsync` with `sourceKey = vote id`, emitted before the emails and only while the re-read row still accepts ballots — a terminal transition mid-send resolves by source key, and a row that does not exist yet cannot be resolved; the vote is read once more after the emit and the notification resolved if it stopped accepting ballots in that gap, since no transaction spans two sections. Here too the status alone is not the test: a vote may be opened minutes from its deadline, and an actionable "cast your ballot" prompt on a vote that no longer takes one is a prompt the member cannot act on; then one email per roster member (`GovernanceEmails.AssemblyVoteOpened`, `MessageCategory.System`, preferred language, link to `/Governance/Votes/{id}`), per-recipient try/catch as in Surveys' invite send, the vote re-read per recipient against a fresh clock so a stop, cancel, extend or the announced time simply passing mid-batch ends it rather than mailing the rest a vote or a deadline that no longer stands (status alone is not the test: a lapsed vote is stored Open until something settles it), each sent row stamped with `NotifiedAt`, conditional on the deadline that email named — an extension landing mid-batch leaves no stamp, so the retry sweep sends that member the deadline now in force instead of the row looking done; audit `AssemblyVoteOpened` (official/indicative counts).
- **Ballot cast/changed:** history row; resolves only the voter’s open-vote notification for this vote after recording, without failing a saved ballot if inbox resolution fails; audit `AssemblyBallotCast` / `AssemblyBallotChanged` (actor = member, entity = the vote, no choice — the ballot id never appears, so an erased member’s retained audit row cannot be joined back to their choice).
- **Stop / Extend / Cancel:** audit with before/after or reason. Cancel emails the roster.
- **After any transition:** the side effects that follow a committed state change (roster email, in-app notification, notification resolve) are best-effort — a failure is logged and the transition stands, since Open/Cancel/Close are irreversible. The one exception is the vote-opened email (never sent for an agenda item, whose electorate gets one email per assembly from Open voting instead, with no retry): an unstamped `NotifiedAt` is a roster member who does not know the vote exists, so the hourly sweep re-sends it to the rows the send never reached, and audits the batch under the job actor. The retry runs while the vote is Open only: "this vote is open, go and vote" is wrong once it has closed.
- **Sweep cancellation and delivery recovery:** selection, current-vote and ballot reads retain the job token, with checkpoints before votes and recipients and before enqueue. Once enqueue starts, the email and its deadline-conditional roster stamp finish with `CancellationToken.None`; cancellation from that unit is a dependency failure. Opening-email retries and closing reminders audit completed deliveries even when the batch is interrupted. Successful stamps prevent repeat delivery, and stable delivery IDs protect retries after uncertain enqueue/marker outcomes. Earlier delivery failures remain visible when a later sweep phase fails or shutdown interrupts it. Vote closure and interrupted-close recovery retain their existing cancellation and repair behavior.
- **Close (any path):** stamps `ClosedAt`, computes and stores the result, resolves the open-vote notification via `INotificationAutoResolve.ResolveBySourceKeyAsync`, audits `AssemblyVoteClosed` / `AssemblyVoteStopped` (job actor via the `jobName` overload of `IAuditLogService.LogAsync` when the hourly `governance-assembly-vote-lapse` job in `ISectionJobs` does it). Any earlier request that sees the deadline passed closes inline before serving.
- **Peek:** peek row + audit `AssemblyVotePeeked`, on an open vote only. A peek request that arrives once the vote is closed writes nothing and redirects to the ordinary results page, so the page's "this peek has been recorded" notice is never shown over an unlogged read.
- **Ballots list (post-close):** audit `AssemblyBallotsViewed`.
- **Mail reachability:** null, empty and whitespace-only notification addresses are skipped. Opening and reminder rows stay unstamped, allowing later sweeps to retry after an address becomes available.

- **Reminder:** never for an agenda item (its `ClosesAt` is a backstop; the Board stops it at the assembly). Otherwise 24h before `ClosesAt`, the clock and the vote both re-read per recipient, one email to roster members with no ballot (`GovernanceEmails.AssemblyVoteReminder`), stamped on the roster row (`ReminderSentAt`) so it never repeats for one deadline — and the stamp is written only while the vote still closes at the time the email named, so an extension landing mid-send leaves the row unstamped for the next sweep rather than standing for a deadline the member was never told; sent by the same hourly job as the lapse sweep. An accepted extension clears the stamps written up to that moment, so the roster is reminded once more when the new deadline comes into range; a later stamp is left alone, because a sweep still running reads the new deadline per recipient and is announcing that one already. Decided 2026-09-10: keep.
- **GDPR export:** `IUserDataContributor` contributes the member's roster rows, current ballots and history under a new export key it declares as `AssemblyVoteService.AssemblyVotes`. Actor-side data (drafted/opened/closed votes, peeks) goes in a second slice, `AssemblyVoteService.AssemblyVoteActions`, and is declared as retained: the acta names the closer and the results page publishes the early-view list. Candidacies (options linked to the member) go in a third, `AssemblyVoteService.AssemblyVoteCandidacies`; erasure clears the link and keeps the label.
- **Unavailable recipients:** opening, reminder and cancellation emails skip a roster row whose resolved account is missing or tombstoned. No delivery stamp is written for a skipped email, and the roster row and ballot remain unchanged. A merged-away ID that resolves to a live survivor remains deliverable.

- **Duplicate accounts:** a merge leaves assembly-vote roster rows and ballots exactly where they are. One human enrolled on a roster twice, and casting two ballots, is a defect in the vote itself, and re-pointing or collapsing the rows would destroy the only record that it happened. Nothing becomes unreachable, because every member-facing read walks the chain instead: `AssemblyVoteService.EffectiveRosterAsync` resolves the viewer to their own roster row or to one left on an account merged into theirs — a row that already carries a ballot wins over every other candidate, the viewer's own included, so a human holding two rows on one vote amends the ballot they cast rather than casting a second, and rows are considered in id order so two reads never disagree. So the survivor of a merge can still see the vote, cast and amend the ballot the frozen roster granted them; and the GDPR export unions `UserInfo.MergedUserIds`, the same chain erasure already follows. Mail follows the same chain: `RecipientsAsync` resolves every roster row's user id through `GetUserInfosAsync`, groups the rows by the resolved human, and mails once — so a row left on a tombstone reaches the survivor, and a human holding two rows on one vote gets one email with both rows stamped.
- **Art. 17 erasure:** roster `UserId` → null (tombstone keeps counts and the stored result valid); ballot and history rows are retained unlinked, because the vote is a legal record of the association (Art. 17(3)(b) / (e)). Declared as partial retention in the section's `ErasureDeclaration`.
- **Account merge (`IUserMerge`):** roster rows and ballots do **not** re-FK from source to target — they record who was entitled when the vote opened and what that entitlement produced, not who holds the account today. Every vote the merged-away account was rostered on gets an audit entry naming that id, so the Board can see the merge found the row and left it standing. The vote's own actor columns (`CreatedByUserId`, `OpenedByUserId`, `ClosedByUserId`) and `governance_assembly_vote_peeks.AdminUserId` do move, so the acta and the published peek list keep naming the surviving human instead of a tombstone.

## Cross-section dependencies

- **Users:** `IUserService` for names, preferred language, active state and the notification address.
- **Auth:** `ISystemRoleService.GetActiveUserIdsInRoleAsync(RoleNames.Board)` for the Board members on the official roster (already a Governance dependency).
- **Teams:** `ITeamService` for the Volunteers team membership (`AllMembers` indicative audience).
- **Email:** `IEmailService.SendAsync` + `GovernanceEmails` messages.
- **Notifications:** `INotificationEmitter` + `INotificationAutoResolve`; new `GovernanceNotificationSources.AssemblyVoteOpened`.
- **Audit:** `IAuditLogService.LogAsync` with the `GovernanceAuditActions` definitions listed above (entity-type strings pinned as literals in Governance's `GovernanceAuditSubjectTypes`).
- **GDPR:** `IUserDataContributor`, `ErasureDeclaration`.
- Nothing new on `Humans.Governance.Contracts`. No other section needs to read votes.

## Mobile

The ballot page is the one surface that must be excellent on a phone: single column, tap targets ≥ 44px, the official text collapsible above the ballot, the current recorded ballot pinned under the form, no JS required to submit. Admin, results and stats pages are desktop-first and only need to not break at phone width.

## Out of scope (v1)

Proxy/delegated votes; quorum determination; secret ballots (use Surveys Asociado-vote mode); PDF minutes; recounts with options removed; Backdoor API reads.

## Decisions (Peter, 2026-09-10)

1. **Open** is Admin-only for the first votes (live testing); moves to BoardOrAdmin afterwards.
2. **Closed results** are visible to every logged-in member.
3. **`BallotDisclosure`** defaults to BoardOnly; switchable per vote.
4. **T-24h reminder** stays.
5. **No shared localized-text type** with Surveys; Governance owns its own.
6. **Statutes** reviewed from `nobodies-collective/legal`; no secrecy rule; the Reglamento de Régimen Interno does not exist yet.
7. **Ties** are reported, never resolved in-system; statutes Art. 10.2 gives the President the casting vote, recorded in the acta.
8. **Visibility:** every member sees every vote and its live stats; only the roster can cast.
9. **Board members are de facto Asociados** and sit on the official roster.

Anything not listed is the implementer's call within this spec.

## Implementation checklist (for the implementing session)

- `memory/architecture/governance-scope.md` is updated in this PR to add assembly votes to Governance's scope.
- Update `Docs/Governance.md` (Concepts, Data Model, Routing, Actors, Invariants, Triggers) and `Docs/data-access.md`, `Docs/authorization.md` in the implementation commit.
- Resx in every supported culture for every member-facing string; admin pages exempt.
- One migration on `GovernanceDbContext`.
- Tests under `tests/Humans.Governance.Tests`: roster snapshot, embargo (no content on any Open read), peek audits, ballot change bumps revision and appends history, official/indicative separation, YesNo verdicts (tie, TwoThirds boundary), ranked pairs (hand-worked cycle steps, seats, exclusion, exact and level ties, the majority boundary, a best pair record without a majority, vacant seats, abstentions outside for and against, a brute-force check against every tie resolution), pair wins sorted by margin before winning votes, the 8-candidate cap, the agenda chain (open, draft, cancelled, closed and tied earlier items, branches only on outcomes the orders produce, later items and other assemblies never excluding, each audience its own chain with the official fallback, an old instant-runoff winner excluded), the chain guards on create, edit and open, the stored ranked verdict, old instant-runoff results still rendering, lapse closes without the job, no reopen, erasure tombstone keeps the stored result; candidate links (saved, locked once open, the two Open link guards, exported, cleared by erasure, rendered beside the label on results).

## Related

- [Board voting](board-voting.md), [Membership tiers](membership-tiers.md), [Governance invariants](../Governance.md)
- Surveys secret-ballot mode: [ranked-choice-voting.md](../../../Humans.Surveys/Docs/features/ranked-choice-voting.md)
- nobodies-collective/Humans#86 (original ask), nobodies-collective/Humans#1151 and nobodies-collective/Humans#1157 (Surveys RCV), peterdrier/Humans#1585 (unlinkable Asociado ballots)
