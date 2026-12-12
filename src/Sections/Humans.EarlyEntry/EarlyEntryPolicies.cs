using Humans.Base.Constants;
using Humans.EarlyEntry.Contracts;
using Humans.Permissions.Contracts;

namespace Humans.EarlyEntry;

internal static class EarlyEntryPolicies
{
    /// <summary>The full cross-source roster: the holders of <see cref="RosterPermission"/>.</summary>
    public const string Roster = "EarlyEntryRoster";
    public const string Manage = "EarlyEntryManage";

    /// <summary>
    /// System-wide. Admin, Board and Early Entry Admin hold it in code; Admin may tick it onto other system roles.
    /// </summary>
    public static readonly Permission RosterPermission = new("EarlyEntry.Roster",
        "EarlyEntry_Permission_Roster_Title", "EarlyEntry_Permission_Roster_Blurb", OwnerKinds: [], TopLevelOnly: false,
        AdminRoles: [RoleNames.Board, EarlyEntryRoles.EarlyEntryAdmin], typeof(EarlyEntryResource));
}
