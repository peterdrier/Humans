using AwesomeAssertions;
using Humans.Base.Data;

namespace Humans.Base.Tests.Data;

public class QueryStatisticsTests
{
    [HumansFact]
    public void GetSnapshot_LaterQueries_PreservesEarlierValues()
    {
        var stats = new QueryStatistics();
        stats.Record("SELECT", "example", 2);
        var first = stats.GetSnapshot().Single();

        stats.Record("SELECT", "example", 7);

        first.Count.Should().Be(1);
        first.TotalMilliseconds.Should().Be(2);
        first.MaxMilliseconds.Should().Be(2);
    }

    [HumansFact]
    public void Record_ConcurrentQueries_CountsEverySample()
    {
        var stats = new QueryStatistics();
        Parallel.For(0, 1000, i => stats.Record("SELECT", "example", i));

        var row = stats.GetSnapshot().Single();
        row.Count.Should().Be(1000);
        row.TotalMilliseconds.Should().Be(499500);
        row.MaxMilliseconds.Should().Be(999);
    }
}
