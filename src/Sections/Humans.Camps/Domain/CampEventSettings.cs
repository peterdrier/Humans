namespace Humans.Camps.Domain;

/// <summary>Camps' own settings for one Settings event row. Absent row = registration closed.</summary>
internal sealed class CampEventSettings
{
    /// <summary>Bare id of Settings' <c>settings_events</c> row; also the primary key.</summary>
    public Guid EventSettingsId { get; init; }

    public bool RegistrationOpen { get; set; }

    /// <summary>Markdown shown at the top of the Register page while this event takes registrations.</summary>
    public string? RegistrationInfo { get; set; }

    public string? FreeWaterUrl { get; set; }
    public string? FreeCampingMapUrl { get; set; }
    public string? FreeCampingGuide { get; set; }
}
