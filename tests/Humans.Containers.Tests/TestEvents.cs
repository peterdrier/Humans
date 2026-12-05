using Humans.Containers.Data;
using Humans.Settings.Contracts;
using Humans.Testing;
using NSubstitute;

namespace Humans.Containers.Tests;

internal static class TestEvents
{
    public static readonly EventSettingsInfo Event = BurnFixtures.Burn(
        id: Guid.Parse("00000000-0000-0000-0098-000000002026"), eventName: "Burn 2026", year: 2026);

    public static readonly EventSettingsInfo NextEvent = BurnFixtures.Burn(
        id: Guid.Parse("00000000-0000-0000-0098-000000002027"), eventName: "Burn 2027", year: 2027);

    public static readonly PlacementEventKey Key = new(Event.Id, Event.Year, OwnsUnstampedRows: true);

    public static ISettingsService Settings(params EventSettingsInfo[] events)
    {
        var settings = Substitute.For<ISettingsService>();
        IReadOnlyList<EventSettingsInfo> all = events.Length > 0 ? events : [Event, NextEvent];
        settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns(all);
        settings.GetActiveEventSettings().Returns(Event);
        return settings;
    }
}
