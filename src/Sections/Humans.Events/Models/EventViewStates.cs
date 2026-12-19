namespace Humans.Events.Models;

// View-only states with no domain enum, so <status-badge> picks their colour from EnumBadgeMap.

internal enum EventListingState
{
    Active,
    Inactive,
}

internal enum EventDuplicateState
{
    PossibleDuplicate,
}

internal enum ScheduleConflictState
{
    Conflict,
}
