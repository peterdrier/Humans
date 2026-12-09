using Humans.Base.Extensions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using NodaTime;

namespace Humans.Governance.Models;

/// <summary>Adds only the RankedChoice form scaffolding to the service DTO; form state is not vote content.</summary>
internal sealed class AssemblyVoteDetailViewModel
{
    public required AssemblyVoteDetail Vote { get; init; }

    /// <summary>One row per option, pre-filled from the viewer's standing ballot when they have one. Empty for a YesNo vote.</summary>
    public IReadOnlyList<AssemblyRankedBallotOptionRow> RankedOptions { get; init; } = [];

    /// <summary>
    /// Set when redisplaying a rejected submission so the voter gets their own answer back;
    /// falling back to the stored ballot could have them fix a rank and silently record an abstention.
    /// </summary>
    public AssemblyBallotChoice? SelectedChoice { get; init; }

    /// <summary>The choice the radios render as checked: the rejected submission's, else the standing ballot's.</summary>
    public AssemblyBallotChoice? ChoiceToShow => SelectedChoice ?? Vote.OwnBallot?.Choice;
}

/// <summary>
/// The ballot form partial: <paramref name="Flow"/> posts back into the assembly voting flow, with
/// <paramref name="Submit"/> as its one large button.
/// </summary>
internal sealed record AssemblyBallotFormModel(AssemblyVoteDetailViewModel Detail, string Submit, bool Flow);

/// <summary><see cref="Selection"/> is the rank chosen in this row, or null when left unranked.</summary>
internal sealed class AssemblyRankedBallotOptionRow
{
    public string OptionKey { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int? Selection { get; set; }
}

/// <summary>
/// Posted ballot form: a YesNo choice, or — for RankedChoice votes — a rank per option.
/// <see cref="Choice"/> selects which; the controller reads <see cref="RankedOptions"/> only
/// when it is <see cref="AssemblyBallotChoice.Ranked"/>.
/// </summary>
internal sealed class AssemblyBallotFormViewModel
{
    public Guid VoteId { get; set; }

    /// <summary>
    /// Nullable on purpose. The enum's zero value is <see cref="AssemblyBallotChoice.Yes"/>, so a
    /// non-nullable property would bind a POST that carries no <c>Choice</c> at all — browser
    /// validation bypassed, a stale form, a hand-rolled request — into a ballot in favour. On a
    /// binding vote a missing choice is a rejected submission, never a guessed one.
    /// </summary>
    public AssemblyBallotChoice? Choice { get; set; }

    public List<AssemblyRankedBallotOptionRow> RankedOptions { get; set; } = [];

    /// <summary>Posted from the assembly voting flow: the answer goes to the flow's next screen.</summary>
    public bool Flow { get; set; }

    /// <summary>
    /// True when a ranked submission gave two options the same rank. Projecting to keys would
    /// hide that from the service's duplicate-key check, and an ambiguous ballot on a binding vote
    /// is rejected, never guessed at.
    /// </summary>
    public bool HasDuplicateRanks()
    {
        // The form posts rank selectors whatever radio is chosen, so a ranking left behind an
        // Abstain is not a contradiction — ToRanking drops it for the same reason.
        if (Choice != AssemblyBallotChoice.Ranked) return false;

        var ranks = RankedOptions
            .Where(r => r.Selection is > 0 && !string.IsNullOrWhiteSpace(r.OptionKey))
            .Select(r => r.Selection!.Value)
            .ToList();

        return ranks.Count != ranks.Distinct().Count();
    }

    /// <summary>
    /// The ordered option keys <c>CastBallotAsync</c> expects: rows with a positive rank,
    /// ascending, blanks dropped. Only meaningful once <see cref="HasDuplicateRanks"/> is
    /// false — the caller checks that first.
    /// </summary>
    public IReadOnlyList<string>? ToRanking()
    {
        if (Choice != AssemblyBallotChoice.Ranked) return null;

        return RankedOptions
            .Where(r => r.Selection is > 0 && !string.IsNullOrWhiteSpace(r.OptionKey))
            .OrderBy(r => r.Selection)
            .Select(r => r.OptionKey)
            .ToList();
    }
}

/// <summary>
/// Draft create/edit form. Carries a per-culture input for every localized field so the Board
/// can author all supported cultures in one page, plus the repeatable RankedChoice option rows.
/// </summary>
internal sealed class AssemblyVoteDraftFormViewModel
{
    /// <summary>Null on the create form; set on edit.</summary>
    public Guid? VoteId { get; set; }

    public Dictionary<string, string> Title { get; set; } = [];
    public Dictionary<string, string> OfficialText { get; set; } = [];
    [BindRequired]
    public string OfficialCulture { get; set; } = CultureCatalog.DefaultCultureCode;
    public string? InfoUrl { get; set; }
    [BindRequired]
    public AssemblyVoteKind Kind { get; set; }
    [BindRequired]
    public RequiredMajority RequiredMajority { get; set; }
    [BindRequired]
    public IndicativeAudience IndicativeAudience { get; set; }
    [BindRequired]
    public BallotDisclosure BallotDisclosure { get; set; }
    public DateTime? AssemblyDate { get; set; }

    /// <summary>Posted as org-zone local time; converted to an <see cref="Instant"/> in <see cref="ToDraft"/>.</summary>
    public DateTime ClosesAt { get; set; }

    /// <summary>RankedChoice options only; ignored for a YesNo vote (fixed Yes/No/Abstain).</summary>
    public List<AssemblyVoteDraftOptionFormRow> Options { get; set; } = [];

    /// <summary>The General Assembly whose agenda this vote is an item of; null for a standalone vote.</summary>
    public Guid? GeneralAssemblyId { get; set; }

    public int? AgendaOrder { get; set; }

    /// <summary>The agenda-item form's one choice; when posted it decides <see cref="Kind"/> and <see cref="RequiredMajority"/>.</summary>
    public AgendaItemType? ItemType { get; set; }

    /// <summary>Shows the reduced agenda-item form: everything about "when" comes from the assembly.</summary>
    public bool IsAgendaItem => GeneralAssemblyId is not null;

    /// <summary>RankedChoice only: how many people the vote elects; blank means one.</summary>
    public int? Seats { get; set; }

    /// <summary>
    /// The election form's role, one of <see cref="ElectionRoles"/>; never stored. Saving one sets the
    /// title in every culture. Anything else, such as <see cref="KeepTitle"/>, keeps the posted title.
    /// </summary>
    public string? Role { get; set; }

    /// <summary>The role choice that keeps an older election's free title.</summary>
    public const string KeepTitle = "keep";

    /// <summary>Each role's <c>Governance_Position_*</c> key suffix and its admin-form name.</summary>
    public static readonly IReadOnlyList<(string Role, string Name)> ElectionRoles =
    [
        ("President", "President"),
        ("VicePresident", "Vice-President"),
        ("Treasurer", "Treasurer"),
        ("Secretary", "Secretary"),
        ("Vocal", "Vocal"),
    ];

    /// <summary>The assembly select's options; filled by the controller, never posted.</summary>
    [BindNever]
    public IReadOnlyList<GeneralAssemblyListItem> Assemblies { get; set; } = [];

    /// <summary>The other items of this vote's assembly, to show which candidates also stand there.</summary>
    [BindNever]
    public IReadOnlyList<GeneralAssemblyAgendaItem> OtherAgendaItems { get; set; } = [];

    public IReadOnlyList<string> Cultures { get; } = CultureCatalog.SupportedCultureCodes;

    /// <summary>Builds the service DTO from the posted form. Authored order is the row order posted.</summary>
    public AssemblyVoteDraft ToDraft(DateTimeZone orgZone)
    {
        var (kind, majority) = ItemType switch
        {
            AgendaItemType.Election => (AssemblyVoteKind.RankedChoice, RequiredMajority.Simple),
            AgendaItemType.Motion => (AssemblyVoteKind.YesNo, RequiredMajority.Simple),
            AgendaItemType.BylawAmendment => (AssemblyVoteKind.YesNo, RequiredMajority.TwoThirds),
            _ => (Kind, RequiredMajority)
        };

        return new AssemblyVoteDraft(
            Title,
            OfficialText,
            OfficialCulture,
            string.IsNullOrWhiteSpace(InfoUrl) ? null : InfoUrl,
            kind,
            majority,
            IndicativeAudience,
            BallotDisclosure,
            AssemblyDate is { } assemblyDate ? LocalDate.FromDateTime(assemblyDate) : null,
            LocalDateTime.FromDateTime(ClosesAt).InZoneLeniently(orgZone).ToInstant(),
            Options
                .Where(row => !row.IsBlank)
                .Select((row, order) => new AssemblyVoteDraftOption(
                    row.Key ?? string.Empty, order, row.Label, row.UserId, string.IsNullOrWhiteSpace(row.Url) ? null : row.Url))
                .ToList(),
            GeneralAssemblyId,
            AgendaOrder,
            Seats);
    }

    /// <summary>Rehydrates the form from a stored draft, for the Edit GET.</summary>
    public static AssemblyVoteDraftFormViewModel FromDraft(Guid voteId, AssemblyVoteDraft draft, DateTimeZone orgZone)
    {
        return new AssemblyVoteDraftFormViewModel
        {
            VoteId = voteId,
            Title = new Dictionary<string, string>(draft.Title, StringComparer.OrdinalIgnoreCase),
            OfficialText = new Dictionary<string, string>(draft.OfficialText, StringComparer.OrdinalIgnoreCase),
            OfficialCulture = draft.OfficialCulture,
            InfoUrl = draft.InfoUrl,
            Kind = draft.Kind,
            RequiredMajority = draft.RequiredMajority,
            IndicativeAudience = draft.IndicativeAudience,
            BallotDisclosure = draft.BallotDisclosure,
            AssemblyDate = draft.AssemblyDate?.ToDateTimeUnspecified(),
            ClosesAt = draft.ClosesAt.InZone(orgZone).ToDateTimeUnspecified(),
            Options = draft.Options
                .OrderBy(o => o.Order)
                .Select(o => new AssemblyVoteDraftOptionFormRow
                {
                    Key = o.Key,
                    Label = new Dictionary<string, string>(o.Label, StringComparer.OrdinalIgnoreCase),
                    UserId = o.UserId,
                    Url = o.Url
                })
                .ToList(),
            GeneralAssemblyId = draft.GeneralAssemblyId,
            AgendaOrder = draft.AgendaOrder,
            ItemType = draft.GeneralAssemblyId is null ? null
                : draft.Kind == AssemblyVoteKind.RankedChoice ? AgendaItemType.Election
                : draft.RequiredMajority == RequiredMajority.TwoThirds ? AgendaItemType.BylawAmendment
                : AgendaItemType.Motion,
            Seats = draft.Seats
        };
    }
}

/// <summary>What an agenda item is, as the Board names it; never stored, only mapped onto Kind and RequiredMajority.</summary>
internal enum AgendaItemType
{
    /// <summary>RankedChoice, simple majority.</summary>
    Election,

    /// <summary>YesNo, simple majority: the budget, an internal regulation, any other proposal.</summary>
    Motion,

    /// <summary>YesNo, two thirds.</summary>
    BylawAmendment
}

/// <summary>
/// One repeatable RankedChoice option row on the draft form: a stable key, a per-culture label and,
/// optionally, the member the candidate is and their own link. The election form leaves the key
/// blank for the service to fill.
/// </summary>
internal sealed class AssemblyVoteDraftOptionFormRow
{
    /// <summary>Blank on a new election candidate; the service fills it.</summary>
    public string? Key { get; set; }
    public Dictionary<string, string> Label { get; set; } = [];
    public Guid? UserId { get; set; }
    public string? Url { get; set; }

    /// <summary>A line added and left empty; it is dropped rather than refusing the whole save.</summary>
    public bool IsBlank =>
        string.IsNullOrWhiteSpace(Key) && UserId is null && string.IsNullOrWhiteSpace(Url)
        && Label.Values.All(string.IsNullOrWhiteSpace);
}

/// <summary>Admin Peek: the live tally, rendered exactly as the results page would, before close.</summary>
internal sealed class AssemblyVotePeekViewModel
{
    public Guid VoteId { get; init; }
    public required AssemblyVoteResult Result { get; init; }

    /// <summary>Who the live count elects on a ranked vote, after the earlier items of its assembly.</summary>
    public AssemblyElections? Elections { get; init; }

    /// <summary>
    /// The authored options, so the rounds table can print labels instead of the raw keys the
    /// counting result is keyed by. An Admin peeking mid-assembly has to read this out loud.
    /// </summary>
    public IReadOnlyList<AssemblyVoteOptionView> Options { get; init; } = [];

    /// <summary>The option's label, falling back to its key when the option is gone.</summary>
    public string LabelFor(string key) =>
        Options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal))?.Label ?? key;
}

/// <summary>Admin/Board ballots list on a closed vote.</summary>
internal sealed class AssemblyVoteBallotsViewModel
{
    public Guid VoteId { get; init; }
    public IReadOnlyList<AssemblyBallotDisclosureRow> Ballots { get; init; } = [];

    /// <summary>The authored options, so a ranking prints the names voters saw rather than the keys.</summary>
    public IReadOnlyList<AssemblyVoteOptionView> Options { get; init; } = [];

    /// <summary>The option's label, falling back to its key when the option is gone.</summary>
    public string LabelFor(string key) =>
        Options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal))?.Label ?? key;
}

/// <summary>Posted Extend action: the new closing time, org-zone local.</summary>
internal sealed class AssemblyVoteExtendFormModel
{
    public Guid VoteId { get; set; }
    public DateTime NewClosesAt { get; set; }

    public Instant ToInstant(DateTimeZone orgZone) =>
        LocalDateTime.FromDateTime(NewClosesAt).InZoneLeniently(orgZone).ToInstant();
}

/// <summary>Posted Cancel action: a required reason (statutes Art. 8.2 exit).</summary>
internal sealed class AssemblyVoteCancelFormModel
{
    public Guid VoteId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>One audience's ranked outcome and its hand-checkable count, rendered by <c>_RankedOutcome</c>.</summary>
/// <param name="Audience">The stored tally, for the pair counts and ballot totals.</param>
/// <param name="Election">Who the count elects after the earlier items of its assembly.</param>
/// <param name="Options">The vote's options, for each key's label and linked member.</param>
internal sealed record RankedOutcomeViewModel(
    AssemblyVoteAudienceResult Audience, AssemblyElection Election, IReadOnlyList<AssemblyVoteOptionView> Options);
