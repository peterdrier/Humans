using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Issues.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Scanner.Controllers;

namespace Humans.Scanner;

/// <summary>
/// <c>Register</c> is empty, but the type must stay: implementing <c>ISection</c> is what makes this assembly a
/// section. Without it the pages 404 with a green build.
/// </summary>
public sealed class Section : SectionBase, IIssueQueueOwner, ISectionAdminNav, ISectionAdminTiles
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
    }

    string IIssueQueueOwner.QueueKey => "Scanner";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Scanner";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["scanner"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [TicketsRoles.TicketsAdmin, RoleNames.Board];

    private static readonly AdminNavItem ScannerLink =
        AdminLink<ScannerController>("Scanner", nameof(ScannerController.Index), "fa-solid fa-qrcode", PolicyNames.ScannerAccess);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() => [AdminGroup([ScannerLink])];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new("scanner.open", "Scanner", null, Weight: 10) { Tools = [ScannerLink] },
    ];
}
