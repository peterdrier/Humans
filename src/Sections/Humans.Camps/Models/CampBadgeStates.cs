namespace Humans.Camps.Models;

// Badge states with no domain enum; <status-badge> takes its colour from the map rows in Section.Register.

internal enum CampCardState
{
    AcceptingMembers,
}

internal enum CampEeState
{
    OverCap,
}

internal enum CampComplianceState
{
    Complete,
}

internal enum CampRegistrationState
{
    Open,
    Closed,
}

internal enum CampRoleSlotState
{
    OverCapacity,
}
