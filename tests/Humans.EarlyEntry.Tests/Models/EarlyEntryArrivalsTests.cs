using AwesomeAssertions;
using Humans.EarlyEntry.Models;
using NodaTime;

namespace Humans.EarlyEntry.Tests.Models;

public sealed class EarlyEntryArrivalsTests
{
    [HumansFact]
    public void ByDay_UnorderedDates_AccumulatesOnSiteByDate()
    {
        var mon = new LocalDate(2027, 6, 21);
        var wed = new LocalDate(2027, 6, 23);

        var days = EarlyEntryArrivals.ByDay([wed, mon, wed, mon, mon]);

        days.Should().Equal(
            new EarlyEntryArrivalDay(mon, Arriving: 3, OnSite: 3),
            new EarlyEntryArrivalDay(wed, Arriving: 2, OnSite: 5));
    }
}
