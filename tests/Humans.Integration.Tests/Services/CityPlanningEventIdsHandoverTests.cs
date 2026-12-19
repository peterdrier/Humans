using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Services;

/// <summary>The city-planning.event-ids handover against the real tables.</summary>
public class CityPlanningEventIdsHandoverTests(HumansTestDatabase database) : EventIdsHandoverTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Apply_UnstampedRows_GetTheirYearsEarliestLiveEvent()
    {
        await SeedEventsAsync();
        var row = Guid.NewGuid();
        var deletedOnly = Guid.NewGuid();
        var noEvent = Guid.NewGuid();
        var stamped = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO city_settings ("Id", "Year", "EventSettingsId", "IsContainerPlacementOpen", "UpdatedAt") VALUES
                ('{row}', {Year}, NULL, false, now()),
                ('{deletedOnly}', {DeletedOnlyYear}, NULL, false, now()),
                ('{noEvent}', {NoEventYear}, NULL, false, now()),
                ('{stamped}', {Year}, '{Later}', false, now());
            """);

        (await PendingFirstColumnAsync("city-planning.event-ids")).Should().Equal(row.ToString());
        (await ApplyAsync("city-planning.event-ids")).Should().Be(1);

        (await EventIdAsync("city_settings", "Id", row)).Should().Be(Earliest.ToString());
        (await EventIdAsync("city_settings", "Id", deletedOnly)).Should().BeNull();
        (await EventIdAsync("city_settings", "Id", noEvent)).Should().BeNull();
        (await EventIdAsync("city_settings", "Id", stamped)).Should().Be(Later.ToString());
        (await AuditAsync("CityPlanningSettingsEventStamped", row)).Should().Be($"Settings row of {Year} given the event Burn {Year} A");
        (await ApplyAsync("city-planning.event-ids")).Should().Be(0);
    }
}
