using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Services;

/// <summary>The tickets.event-ids handover against the real tables.</summary>
public class TicketsEventIdsHandoverTests(HumansTestDatabase database) : EventIdsHandoverTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Apply_UnstampedRecords_GetTheirYearsEarliestLiveEvent()
    {
        await SeedEventsAsync();
        var user = Guid.NewGuid();
        var record = Guid.NewGuid();
        var cleared = Guid.NewGuid();
        var deletedOnly = Guid.NewGuid();
        var noEvent = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO ticket_event_participations ("Id", "UserId", "Year", "EventSettingsId", "Status", "Source") VALUES
                ('{record}', '{user}', {Year}, NULL, 'Attended', 'TicketSync'),
                ('{cleared}', '{Guid.NewGuid()}', {Year}, NULL, NULL, 'UserDeclared'),
                ('{deletedOnly}', '{user}', {DeletedOnlyYear}, NULL, 'Attended', 'AdminBackfill'),
                ('{noEvent}', '{user}', {NoEventYear}, NULL, 'Ticketed', 'TicketSync');
            """);

        (await PendingFirstColumnAsync("tickets.event-ids")).Should().BeEquivalentTo([record.ToString(), cleared.ToString()]);
        (await ApplyAsync("tickets.event-ids")).Should().Be(2);

        (await EventIdAsync("ticket_event_participations", "Id", record)).Should().Be(Earliest.ToString());
        (await EventIdAsync("ticket_event_participations", "Id", cleared)).Should().Be(Earliest.ToString());
        (await EventIdAsync("ticket_event_participations", "Id", deletedOnly)).Should().BeNull();
        (await EventIdAsync("ticket_event_participations", "Id", noEvent)).Should().BeNull();
        (await AuditAsync("ParticipationEventStamped", user)).Should().Be($"Participation of {Year} given the event Burn {Year} A");
        (await ApplyAsync("tickets.event-ids")).Should().Be(0);
    }
}
