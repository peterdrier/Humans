using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Services;

/// <summary>The containers.event-ids handover against the real tables.</summary>
public class ContainersEventIdsHandoverTests(HumansTestDatabase database) : EventIdsHandoverTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Apply_UnstampedPlacements_GetTheirYearsEarliestLiveEvent()
    {
        await SeedEventsAsync();
        var container = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO containers ("Id", "Name", "CreatedAt", "UpdatedAt") VALUES ('{container}', 'Seeded', now(), now());
            INSERT INTO container_placements ("ContainerId", "Year", "EventSettingsId", "CreatedAt", "UpdatedAt") VALUES
                ('{container}', {Year}, NULL, now(), now()),
                ('{container}', {DeletedOnlyYear}, NULL, now(), now()),
                ('{container}', {NoEventYear}, NULL, now(), now());
            """);

        (await PendingFirstColumnAsync("containers.event-ids")).Should().Equal(container.ToString());
        (await ApplyAsync("containers.event-ids")).Should().Be(1);

        (await PlacementEventIdAsync(container, Year)).Should().Be(Earliest.ToString());
        (await PlacementEventIdAsync(container, DeletedOnlyYear)).Should().BeNull();
        (await PlacementEventIdAsync(container, NoEventYear)).Should().BeNull();
        (await AuditAsync("ContainerPlacementEventStamped", container)).Should().Be($"Placement of {Year} given the event Burn {Year} A");
        (await ApplyAsync("containers.event-ids")).Should().Be(0);
    }
}
