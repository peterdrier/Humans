using Humans.Base.Interfaces;
using AwesomeAssertions;
using Humans.Base.Models;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Tickets.Tests;

public class SectionAccessMatrixTests
{
    [HumansFact]
    public async Task Tiles_NoActiveEvent_OmitsHolderCount()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetActiveEventSettings().Returns((EventSettingsInfo?)null);
        using var services = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single();

        var value = await tile.Value!(services, CancellationToken.None);

        tile.Policy.Should().Be(TicketsPolicies.Read);
        value!.Display.Should().Be("—");
        value.Detail.Should().Be("no active event");
    }

    [HumansFact]
    public void Tiles_TicketTools_CarryTheirDestinationPolicies()
    {
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single();

        tile.Tools.Select(tool => (tool.Label, tool.Controller, tool.Action, tool.Policy)).Should().Equal(
            ("Find an order", "TicketsSupportAdmin", "Lookup", TicketsPolicies.Read),
            ("Sales", "TicketsSalesAdmin", "Index", TicketsPolicies.Read));
    }

    private static AccessMatrixData Matrix() =>
        ((ISectionAccessMatrix)new Section()).AccessMatrices.Should().ContainSingle().Subject;

    [HumansFact]
    public void AccessMatrix_Tickets_UsesPageKey()
    {
        var matrix = Matrix();

        matrix.Key.Should().Be("Tickets");
        matrix.SectionName.Should().Be("Tickets");
        matrix.Order.Should().Be(70);
        matrix.Roles.Should().Equal("Board", "TicketsAdmin");
    }

    [HumansFact]
    public void AccessMatrix_MatchesFeatureRowPin()
    {
        Matrix().Features
            .Select(f => $"{f.Name}: {string.Join(", ", f.RoleAccess.Select(kv => $"{kv.Key}={kv.Value}"))}")
            .Should().Equal(
                "View tickets & orders: Board=Allowed, TicketsAdmin=Allowed",
                "Sync operations: Board=Denied, TicketsAdmin=Allowed",
                "Discount codes: Board=Allowed, TicketsAdmin=Allowed");
    }
}
