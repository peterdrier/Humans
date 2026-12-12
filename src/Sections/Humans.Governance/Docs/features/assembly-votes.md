<!-- freshness:triggers
  src/Sections/Humans.Governance/**
-->
<!-- freshness:flag-on-change
  Governance member, Board and administrator journeys described below.
-->

# Assembly Votes

Asociados vote on the association's binding motions and elections, with a separate indicative audience when configured. [Governance.md](../Governance.md) owns the recorded-ballot model, frozen electorate, embargo, disclosure, lifecycle, counting and notification rules, including [Peter's recorded design decisions](../Governance.md#assembly-design-decisions-peter-2026-09-10). Surveys' secret ballots remain a separate feature.

## User Stories

### US-V1: Board prepares a vote

As a Board member, I draft the binding text, translations and voting settings. For an agenda election I select the office and candidates, reusing candidate identities across items, and review translated blanks before opening.

### US-V2: Admin opens voting

As an Admin, I open a prepared vote so the eligible electorate is fixed and receives the appropriate notice and ballot link.

### US-V3: Cast and change my ballot

As a roster member, I vote from my phone, review my recorded ballot and amend it before closing. In an election I order candidates I accept and leave others unranked; an assembly's items I vote one per screen from its "Vote now" button, and its vote pages send me there to vote.

### US-V4: Close the vote

As an Admin, I stop voting when the assembly is ready to decide. A vote that reaches its deadline closes automatically so late ballots cannot enter its result.

### US-V5: Follow participation

As a human, I see turnout and revision activity while voting is open, without seeing choices or the live tally.

### US-V6: Inspect an emergency tally transparently

As an Admin, I use the audited Peek when an emergency requires it. As a human reading the closed results, I can see who looked early and when.

### US-V7: Read the result and minutes summary

As a human, I read the results of a whole assembly on one page (totals only, nobody's ballot), official and indicative results separately, and inspect the counting explanation. As the Secretary, I copy the acta summary or download the tally CSV for the minutes, including unresolved ties or vacant seats.

### US-V8: Trace what happened

As a Board member, I inspect the audit trail for lifecycle changes and ballot events (who voted and when, never what), so the association can account for the decision. Who voted what is never on a screen: in an emergency it is looked up in the database.

## Related Features

[General Assembly agenda](general-assembly.md) covers meeting preparation and whole-agenda actions. [Board Voting](board-voting.md) covers tier-application decisions. [Surveys ranked-choice voting](../../../Humans.Surveys/Docs/features/ranked-choice-voting.md) covers survey ballots.
