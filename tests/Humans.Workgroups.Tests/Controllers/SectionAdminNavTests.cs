using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Workgroups.Controllers;

namespace Humans.Workgroups.Tests.Controllers;

public sealed class SectionAdminNavTests
{
    [HumansFact]
    public void Tiles_Queue_LinksToAuthorizedRegister()
    {
        var section = new Section();
        var register = ((ISectionAdminNav)section).Groups().Single().Items.Single();
        var tile = ((ISectionAdminTiles)section).Tiles().Single();

        tile.Policy.Should().Be(PolicyNames.BoardOrAdmin);
        tile.Tools.Single().Should().Be(register with { Label = "View register" });
    }

    [HumansFact]
    public void AdminSidebar_AlwaysContributesTheAuthorizedSetupDestination()
    {
        ISectionAdminNav navigation = new Section();

        var item = navigation.Groups().SelectMany(g => g.Items).Single();

        item.Controller.Should().Be(nameof(WorkgroupsAdminController).Replace("Controller", "", StringComparison.Ordinal));
        item.Action.Should().Be(nameof(WorkgroupsAdminController.Index));
        item.Policy.Should().Be(PolicyNames.BoardOrAdmin);
    }
}
