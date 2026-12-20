using Humans.Governance.Domain;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

/// <summary>
/// One General Assembly in the admin list, the vote form's assembly select and the calendar feed.
/// <paramref name="Intro"/> is resolved to the current culture; <paramref name="MeetingUrl"/> as on
/// <see cref="GeneralAssemblyAgenda"/>. <paramref name="VotingOpenedAt"/> is when its first agenda item opened;
/// <paramref name="Voters"/> counts people with an official ballot on any of its items, out of
/// <paramref name="Electorate"/>, the people on any opened item's official roster.
/// </summary>
internal sealed record GeneralAssemblyListItem(
    Guid Id,
    Instant StartsAt,
    string Location,
    string? MeetingUrl,
    string Intro,
    Instant? AnnouncedAt,
    int ItemCount,
    Instant? VotingOpenedAt,
    int Voters,
    int Electorate);

/// <summary>
/// An assembly and its agenda, resolved to the viewer's culture. Items include drafts, read-only:
/// the agenda is the published motions, not the ballots. <paramref name="MeetingUrl"/> is
/// <paramref name="Location"/> when that is a safe http(s) link, else null. <paramref name="VotingOpenedAt"/>
/// is when its first item opened.
/// </summary>
internal sealed record GeneralAssemblyAgenda(
    Guid Id,
    Instant StartsAt,
    string Location,
    string? MeetingUrl,
    string Intro,
    Instant? AnnouncedAt,
    IReadOnlyList<GeneralAssemblyAgendaItem> Items,
    Instant? VotingOpenedAt);

/// <summary>
/// One agenda item: the vote's text and settings, never its participation or tally.
/// <paramref name="Options"/> are a ranked vote's candidates in authored order; empty otherwise.
/// </summary>
internal sealed record GeneralAssemblyAgendaItem(
    Guid VoteId,
    int? AgendaOrder,
    string Title,
    string OfficialText,
    string OfficialCulture,
    bool IsTranslation,
    AssemblyVoteKind Kind,
    RequiredMajority RequiredMajority,
    string? InfoUrl,
    AssemblyVoteStatus Status,
    IReadOnlyList<AssemblyVoteOptionView> Options,
    int? Seats = null);

/// <summary>
/// An assembly that has started and has no item open. <paramref name="ResultsAt"/> is when its last closed item
/// closed; null when none closed (nothing to show results for). <paramref name="ResultsAreNew"/>: results came in
/// within the last two weeks, so the assembly still shows as a card above the past list.
/// </summary>
internal sealed record PastAssembly(Guid Id, Instant StartsAt, Instant? ResultsAt, bool ResultsAreNew);

/// <summary>
/// <paramref name="Ballots"/> still holding a choice on the assembly's items. <paramref name="UnlocksAt"/> is when
/// they may be shredded: 41 days after its last item closed; null while an item is open or none has closed.
/// <paramref name="Unlocked"/>: that time has passed.
/// </summary>
internal sealed record BallotShred(int Ballots, Instant? UnlocksAt, bool Unlocked);

/// <summary>An assembly's agenda and, by vote id, the totals of each closed item: no ballot of anyone.</summary>
internal sealed record AssemblyResults(
    GeneralAssemblyAgenda Agenda, IReadOnlyDictionary<Guid, AssemblyVoteResultsView> Results);

/// <summary>Authored content of an assembly, as submitted by the Board.</summary>
internal sealed record GeneralAssemblyDraft(
    Instant StartsAt,
    string Location,
    IReadOnlyDictionary<string, string> Intro);

/// <summary>
/// A GitHub pull request linked from an agenda item. Untrusted text: <paramref name="Body"/> renders only through
/// the sanitized Markdown renderer, everything else HTML-encoded.
/// </summary>
internal sealed record GitHubPullRequestPreview(
    string Title,
    string Body,
    IReadOnlyList<GitHubPullRequestFile> Files);

/// <summary>One changed file; <paramref name="Patch"/> is null when GitHub sends no diff (binary or too large).</summary>
internal sealed record GitHubPullRequestFile(string FileName, string? Patch);
