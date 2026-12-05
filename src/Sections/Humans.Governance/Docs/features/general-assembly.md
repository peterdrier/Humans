<!-- freshness:triggers
  src/Sections/Humans.Governance/Domain/GeneralAssembly.cs
  src/Sections/Humans.Governance/Controllers/GovernanceAssemblyAdminController.cs
  src/Sections/Humans.Governance/Services/AssemblyVoteService.cs
  src/Sections/Humans.Governance/Services/GitHubPullRequestSource.cs
  src/Sections/Humans.Governance/Services/Contributors/GeneralAssemblyCalendarContributor.cs
-->

# General Assembly agenda

The Board builds the agenda for a General Assembly in Humans, members read it on `/Governance`, and one
press emails it to the association in each person's language.

## Model

- `GeneralAssembly` (`governance_general_assemblies`): start (`Instant`, shown in the org time zone), place
  (free text, or the meeting link), a per-culture Markdown intro, `AnnouncedAt`. A place that passes the
  vote information link's check (absolute http or https) is the meeting link: the agenda page and the
  home card show it as "Join the meeting" and the announcement email links it; anything else shows as
  written. No title and no user ids; the audit log holds
  who created, edited and announced it.
- **An agenda item is a draft `AssemblyVote`** with `GeneralAssemblyId` and `AgendaOrder` set. Nothing is
  copied when voting starts: the same rows open. An item has no date of its own. Saving a vote on an
  agenda sets its `AssemblyDate` from the assembly's start and its `ClosesAt` to the start plus 7 days
  (`AssemblyVoteService.AgendaItemBackstop`), whatever was typed; editing the assembly moves both on its
  Draft items, and Open or Closed items keep theirs. That `ClosesAt` is only a backstop for a vote nobody
  stopped: it is never shown to members or mailed as a deadline.
- What an item is, as the Board names it: an **election** (RankedChoice, simple majority), a **motion**
  (YesNo, simple majority: the budget, an internal regulation, any other proposal) or a **bylaw
  amendment** (YesNo, two thirds). No type is stored; the form maps the choice onto `Kind` and
  `RequiredMajority` and reads it back from them.
- Supporting documents and the legal-repo pull request go as Markdown links in the official text, plus
  the vote's information link.
- An election is one RankedChoice item per office, each with its `Seats` (Secretary 1, Vocales 2),
  saved with no options until the candidates are known; it cannot open with fewer than two.
- **The ranked items form a chain in agenda order:** someone elected in an earlier ranked item (same
  option key) is left out of every later one, so order the offices as they should be filled. The later
  item names nobody while an earlier one is still open, and shows each possible outcome while an earlier
  one has a tied seat. The statutes list the offices as President, Vice President, Secretary,
  Treasurer, then Vocales (Art. 11.1), but the chain follows the agenda order, not that list. Each
  ranked item opens only with its own agenda number and after every earlier ranked draft has opened,
  and once a ranked item has opened no ranked item can be placed before it. Each
  office needs more votes for than against (Art. 11.2), so a seat can stay vacant. Rules:
  [`assembly-votes.md`](assembly-votes.md#ranked-pairs).
- The demo story builds one unannounced assembly with Secretary (1 seat), Vocales (2 seats; two of its
  four made-up candidates also stand for Secretary), a budget motion and a statutes amendment. Each
  candidate is linked to a demo cast member, the same member under the same key in both elections.

## Who sees what

| Viewer | Before announcement | After |
|---|---|---|
| Member | nothing (404, no home card) | `/Governance/Assembly/{id}` and the home card |
| Board, Admin | both, marked "not announced yet" | both |

`/Governance` shows one home card for every assembly still to start that the viewer may see, soonest first.

Items show title, text, kind and majority line, information link and status; opened or closed items link
to their vote page. `/Governance/Votes` and the vote page keep hiding drafts.

When the information link is a GitHub pull request (`https://github.com/{owner}/{repo}/pull/{n}`), the
item also carries a folded "Read the proposed change here" section: the PR title, its description through
the sanitized Markdown renderer, and each changed file's diff with added and removed lines marked. It is
read with the `GitHubSettings` token (the legal repo is private) and cached 10 minutes, 1 minute after a
failure; when GitHub cannot be read the item shows only the link. Any GitHub repo the token can read is
shown, so the Board links only PRs members may see. At most 100 files; the link has the rest.

## Calendar

`GeneralAssemblyCalendarContributor` (`ICalendarFeedContributor`) puts each **announced** assembly on every
member's personal feed and on the community calendar; an unannounced one is on neither. Title "General
Assembly" in the reader's language, the intro as description, start at `StartsAt` and an assumed two-hour
end (no end is stored), details link `/Governance/Assembly/{id}`, uid `general-assembly-{id}@humans.nobodies.team`.
A meeting-link place is the item's location link; any other place is its location text. It reads
`IAssemblyVoteService.GetAssembliesAsync`, which settles no vote.

## Admin

`/Governance/Assembly/Admin` (BoardOrAdmin, English only): list, create and edit with **Save & translate
blanks**, the agenda table, and "Add item". An assembly is deleted only once it has no items. Edits stay
allowed after the announcement.

"Add item", and Edit of a draft on an agenda, show the vote form reduced to an agenda item
(`_AgendaItemSettings.cshtml` in place of the Settings card): "What is this item?" (election, motion,
bylaw amendment), title, official text, official culture, information link, agenda order (prefilled with
the next position). An election shows instead only its role (President, Vice-President, Treasurer,
Secretary, Vocal: saving one sets the title in every culture from the `Governance_Position_*` strings;
an older election's free title shows as an extra choice that keeps it), seats, "Link to the candidates
page" (the information link) and one line per candidate (member, name, link), from
`_ElectionItem.cshtml`. Candidates standing in the assembly's other elections can be added with one
press, keeping their key. The title and text cards stay in the form, hidden, so they post what is stored. Kind, majority, dates, the
assembly picker, indicative audience and ballot disclosure are not shown: the last two keep their stored
values (None and BoardOnly on a new item). The page names the assembly with a link back, and saving or
cancelling returns to it. A vote not on an agenda keeps the full form.

## Announce (AdminOnly)

- Audience: Asociados and Board (default), plus Colaboradores, or all members — the `IndicativeAudience`
  values, resolved by the same roster code that freezes an opened vote's electorate. Nothing is persisted.
- Stamps `AnnouncedAt` once, then emails each recipient in their language (`MessageCategory.System`): date,
  time, place, intro, numbered items each with "Yes/no vote, simple majority", "Yes/no vote, two-thirds
  majority" or "Election", and the agenda link.
- The delivery id hashes assembly, user and the rendered subject and body. Pressing again mails only
  people who did not get this exact text; a corrected agenda goes to everyone.
- One `GeneralAssemblyAnnounced` audit entry per press, with the audience and recipient count. A failed
  send is logged and skipped, like the vote-opened email.
- **Preview** shows the email exactly as the signed-in admin would get it, and **Send to me** mails it to
  that admin alone. Neither stamps `AnnouncedAt` nor carries the delivery id, so a later Announce still
  mails that admin.

## Voting (AdminOnly)

The agenda card carries its buttons, each behind a confirmation. Opening comes in two forms: **Open
voting, email everyone**, and **Open voting, email Board only**, which opens the same way (voting is open
for the whole electorate) but sends the opening email only to the Board members on the rosters, so the
Board can try it first. While any item is Open, **Email everyone that voting is open** sends that email to
the whole electorate of the open items; those already sent the same text are not mailed again.

- **Open voting** (shown while any item is Draft) opens every Draft item in agenda order through the
  per-vote Open, so every Open guard applies. At the first refusal it stops and shows that item and the
  same reason the Assembly Votes page gives; items opened before it stay open. Each open writes its own
  `AssemblyVoteOpened` entry.
- It then emails each member of the opened items' rosters (official and indicative) once, in their
  language (`GovernanceEmails.GeneralAssemblyVotingOpened`): the items they may vote on, each election
  with its candidates, that voting ends when the Board closes it during the assembly on its date and
  time, and the agenda link `/Governance/Assembly/{id}`. The delivery id hashes assembly, user and the
  rendered text, as the announcement's does; pressing again after adding a late item mails only for the
  newly opened items, and a press that opens nothing mails nobody. One `GeneralAssemblyVotingOpened`
  audit entry per press with the item and recipient counts. A failed send is logged and skipped; there
  is no retry.
- An agenda item never sends the per-vote "a vote is open, it closes on" email, whichever button opened
  it (the per-vote Open on Assembly Votes sends only the in-app alert), and never the T-24h closing-soon
  reminder.
- **Stop voting** (shown while any item is Open) stops every Open item through the per-vote Stop, each
  with its own `AssemblyVoteStopped` entry. It runs to the end even if the request is cancelled, so the
  agenda never stays half open.
- While an item is Draft or Open, member pages say "Voting ends during the assembly" instead of a
  closing date; once closed they show when it closed.

## Not built

Quorum, proxies, minutes, attendance, new roles.
