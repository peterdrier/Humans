using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public sealed class BclDateTypeAnalyzerTests
{
    private const string NodaStub = """
        namespace NodaTime
        {
            public readonly struct Instant
            {
                public System.DateTime ToDateTimeUtc() => default;
                public static Instant FromDateTimeUtc(System.DateTime value) => default;
            }
        }
        """;

    private static async Task<string[]> FlaggedAsync(string source)
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new BclDateTypeAnalyzer(), "Humans.Events", source, referencedSource: NodaStub);
        return diagnostics
            .Where(d => string.Equals(d.Id, BclDateTypeAnalyzer.DiagnosticId, StringComparison.Ordinal))
            .Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split('\'')[1])
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    [HumansFact]
    public async Task Analyze_DeclaredBclDates_Fire()
    {
        var flagged = await FlaggedAsync("""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            public record Row(DateOnly Day);
            public class Model
            {
                private DateTime _at;
                public DateTimeOffset? Seen { get; set; }
                public Task<List<TimeOnly>> LoadAsync() => Task.FromResult(new List<TimeOnly>());
                public void Set(DateTime when) { _at = when; }
            }
            """);

        flagged.Should().Equal("Day", "LoadAsync", "Seen", "_at", "when");
    }

    [HumansFact]
    public async Task Analyze_EdgeUses_Pass()
    {
        var flagged = await FlaggedAsync("""
            using System;
            using NodaTime;
            public class Model : IComparable<DateTime>
            {
                public Instant At { get; set; }
                public DateTime AtUtc => At.ToDateTimeUtc();
                public static Instant From(DateTime value) => Instant.FromDateTimeUtc(value);
                public int CompareTo(DateTime other) => 0;
                public override string ToString() { var now = DateTime.UtcNow; return now.ToString("O"); }
            }
            """);

        flagged.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_ExpressionBodyWithoutNodaTime_Fires()
    {
        var flagged = await FlaggedAsync("""
            using System;
            public class Model
            {
                public DateTime Now => DateTime.UtcNow;
            }
            """);

        flagged.Should().Equal("Now");
    }
}
