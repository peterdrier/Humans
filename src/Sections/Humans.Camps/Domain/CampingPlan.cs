namespace Humans.Camps.Domain;

internal enum CampingChoice { Named, Free, Decline }
internal enum CampingVisibility { Private, Group, Everyone }

/// <summary>One answer per event. No row means the question is unanswered.</summary>
internal sealed class CampingPlan
{
    public Guid Id { get; init; }
    public Guid EventSettingsId { get; init; }
    public Guid UserId { get; set; }
    public CampingChoice Choice { get; set; }
    public CampingVisibility Visibility { get; set; }

    // Sharing ends with this specific confirmation, even if the person later rejoins the same camp.
    public Guid? CampMemberId { get; set; }
}
