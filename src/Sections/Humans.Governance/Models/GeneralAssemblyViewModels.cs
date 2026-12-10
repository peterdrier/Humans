using Humans.Base.Extensions;
using Humans.Governance.Data;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NodaTime;

namespace Humans.Governance.Models;

/// <summary>General Assembly create/edit form; the edit page also lists the agenda and the announce form.</summary>
internal sealed class GeneralAssemblyFormViewModel
{
    /// <summary>Null on the create form; set on edit.</summary>
    public Guid? AssemblyId { get; set; }

    /// <summary>Posted as org-zone local time; converted to an <see cref="Instant"/> in <see cref="ToDraft"/>.</summary>
    [BindRequired]
    public DateTime StartsAt { get; set; }

    public string Location { get; set; } = string.Empty;

    public Dictionary<string, string> Intro { get; set; } = [];

    /// <summary>The agenda shown under the edit form; filled by the controller, never posted.</summary>
    [BindNever]
    public GeneralAssemblyAgenda? Agenda { get; set; }

    /// <summary>Roster and ballot counts of each agenda item, by vote id; filled by the controller, never posted.</summary>
    [BindNever]
    public IReadOnlyDictionary<Guid, AssemblyVoteParticipation> Participation { get; set; } = new Dictionary<Guid, AssemblyVoteParticipation>();

    public IReadOnlyList<string> Cultures { get; } = CultureCatalog.SupportedCultureCodes;

    public GeneralAssemblyDraft ToDraft(DateTimeZone orgZone) =>
        new(LocalDateTime.FromDateTime(StartsAt).InZoneLeniently(orgZone).ToInstant(), Location, Intro);

    public static GeneralAssemblyFormViewModel FromDraft(Guid assemblyId, GeneralAssemblyDraft draft, DateTimeZone orgZone)
    {
        return new GeneralAssemblyFormViewModel
        {
            AssemblyId = assemblyId,
            StartsAt = draft.StartsAt.InZone(orgZone).ToDateTimeUnspecified(),
            Location = draft.Location,
            Intro = new Dictionary<string, string>(draft.Intro, StringComparer.OrdinalIgnoreCase)
        };
    }
}

/// <summary>An assembly with the viewer's voting steps: the assembly card, the agenda page and its vote button.</summary>
internal sealed record AssemblyVotingViewModel(GeneralAssemblyAgenda Agenda, AssemblyVoteSteps Steps);

/// <summary>One step of the voting flow; <see cref="Recorded"/> is the step whose vote was just saved.</summary>
internal sealed class AssemblyVoteItemViewModel
{
    public required GeneralAssemblyAgenda Agenda { get; init; }
    public required AssemblyVoteSteps Steps { get; init; }
    public required AssemblyVoteDetailViewModel Ballot { get; init; }
    public AssemblyVoteStep? Recorded { get; init; }
}

/// <summary>A non-draft agenda item on "Your votes", with the viewer's own ballot only.</summary>
internal sealed record AssemblyVoteSummaryRow(int Number, AssemblyVoteDetail Vote, bool IsStep);

internal sealed record AssemblyVoteSummaryViewModel(
    GeneralAssemblyAgenda Agenda, AssemblyVoteSteps Steps, IReadOnlyList<AssemblyVoteSummaryRow> Rows);

/// <summary>The admin list of assemblies in time order; those from earlier days sit in a collapsed archive.</summary>
internal sealed record GeneralAssemblyListViewModel(
    IReadOnlyList<GeneralAssemblyListItem> Current,
    IReadOnlyList<GeneralAssemblyListItem> Archive);
