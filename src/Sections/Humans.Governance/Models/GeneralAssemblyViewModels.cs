using Humans.Base.Extensions;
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

    public IReadOnlyList<string> Cultures { get; } = CultureCatalog.SupportedCultureCodes;

    public GeneralAssemblyDraft ToDraft(DateTimeZone orgZone) =>
        new(LocalDateTime.FromDateTime(StartsAt).InZoneLeniently(orgZone).ToInstant(), Location, Intro);

    public static GeneralAssemblyFormViewModel FromDraft(Guid assemblyId, GeneralAssemblyDraft draft, DateTimeZone orgZone)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return new GeneralAssemblyFormViewModel
        {
            AssemblyId = assemblyId,
            StartsAt = draft.StartsAt.InZone(orgZone).ToDateTimeUnspecified(),
            Location = draft.Location,
            Intro = new Dictionary<string, string>(draft.Intro, StringComparer.OrdinalIgnoreCase)
        };
    }
}
