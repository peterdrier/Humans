using Humans.Email.Contracts;
using Humans.Notifications.Contracts;

namespace Humans.Shifts;

/// <summary>The notification sources this section emits. Names are stored on rows: never change one.</summary>
internal sealed class ShiftsNotificationSources : NotificationSourceContributor
{
    public static readonly NotificationSourceDefinition ShiftCoverageGap = new("ShiftCoverageGap", MessageCategory.VolunteerUpdates);

    /// <summary>Confirm, bail or cancel.</summary>
    public static readonly NotificationSourceDefinition ShiftSignupChange = new("ShiftSignupChange", MessageCategory.VolunteerUpdates, Retired: true);

    /// <summary>A team's rotas were copied from a past event and wait for its coordinators to publish them.</summary>
    public static readonly NotificationSourceDefinition ShiftsReady = new("ShiftsReady", MessageCategory.VolunteerUpdates);

    /// <summary>Enrolled (voluntold) by a coordinator.</summary>
    public static readonly NotificationSourceDefinition ShiftAssigned = new("ShiftAssigned", MessageCategory.VolunteerUpdates);

    /// <summary>A coordinator approved or refused the volunteer's own signup.</summary>
    public static readonly NotificationSourceDefinition ShiftSignupReviewed = new("ShiftSignupReviewed", MessageCategory.VolunteerUpdates);

    /// <summary>Monday's summary of a department's signups, to its coordinators and Shifts Admins.</summary>
    public static readonly NotificationSourceDefinition ShiftWeeklyDigest = new("ShiftWeeklyDigest", MessageCategory.VolunteerUpdates);

    internal static string Key(Guid shiftId) => shiftId.ToString();
}
