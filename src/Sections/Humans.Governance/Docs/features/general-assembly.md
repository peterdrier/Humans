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
  copied when voting starts: the Admin opens the same row from Assembly Votes. Saving a vote on an
  agenda sets its `AssemblyDate` from the assembly's start, and editing the assembly moves its drafts'
  dates with it.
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
blanks**, the agenda table, and "Add item", which opens the vote draft form with the assembly and next
position filled in. An assembly is deleted only once it has no items. Edits stay allowed after the
announcement.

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

## Not built

Quorum, proxies, minutes, attendance, an "open all" button, new roles, multi-seat counting, changes to
the ranking screen.
