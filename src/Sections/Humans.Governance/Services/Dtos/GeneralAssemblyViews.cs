using Humans.Governance.Domain;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

/// <summary>One General Assembly in the admin list and the vote form's assembly select.</summary>
internal sealed record GeneralAssemblyListItem(
    Guid Id,
    Instant StartsAt,
    string Location,
    Instant? AnnouncedAt,
    int ItemCount);

/// <summary>
/// An assembly and its agenda, resolved to the viewer's culture. Items include drafts, read-only:
/// the agenda is the published motions, not the ballots. <paramref name="MeetingUrl"/> is
/// <paramref name="Location"/> when that is a safe http(s) link, else null.
/// </summary>
internal sealed record GeneralAssemblyAgenda(
    Guid Id,
    Instant StartsAt,
    string Location,
    string? MeetingUrl,
    string Intro,
    Instant? AnnouncedAt,
    IReadOnlyList<GeneralAssemblyAgendaItem> Items);

/// <summary>One agenda item: the vote's text and settings, never its participation or tally.</summary>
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
    AssemblyVoteStatus Status);

/// <summary>Authored content of an assembly, as submitted by the Board.</summary>
internal sealed record GeneralAssemblyDraft(
    Instant StartsAt,
    string Location,
    IReadOnlyDictionary<string, string> Intro);
