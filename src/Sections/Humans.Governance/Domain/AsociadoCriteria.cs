namespace Humans.Governance.Domain;

/// <summary>
/// The membership policy's alternative criteria (Policies/Membership.md §1.4 in the legal repo), of which an
/// Asociado applicant must meet at least one. Stored by name: never rename a value.
/// </summary>
[Flags]
internal enum AsociadoCriteria
{
    None = 0,

    OriginalElector = 1,

    EventLead = 2,

    VolunteerAndBurnContributor = 4,

    RepeatAttendeeAndBurnLead = 8,

    SustainedRole = 16,
}
