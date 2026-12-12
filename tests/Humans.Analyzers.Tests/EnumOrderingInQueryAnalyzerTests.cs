using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class EnumOrderingInQueryAnalyzerTests
{
    private const string Source = """
        using System.Collections.Generic;
        using System.Linq;

        namespace Humans.Profiles.Data
        {
            public enum Visibility { BoardOnly, MyTeams, AllActiveProfiles }

            public sealed record Field(Visibility Visibility, Visibility? Override, int Rank);

            public static class Queries
            {
                public static IQueryable<Field> Visible(IQueryable<Field> fields, Visibility level) =>
                    fields.Where(f => f.Visibility >= level || f.Override < level);

                public static IQueryable<Field> Ranked(IQueryable<Field> fields) =>
                    fields.Where(f => f.Rank > 2);

                public static IEnumerable<Field> InMemory(IEnumerable<Field> fields, Visibility level) =>
                    fields.Where(f => f.Visibility >= level);
            }
        }
        """;

    [HumansFact]
    public async Task Analyze_EnumOrderingInExpressionTree_Fires()
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(new EnumOrderingInQueryAnalyzer(), "Humans.Profiles", Source);

        diagnostics.Should().HaveCount(2);
        diagnostics.Should().OnlyContain(d => string.Equals(d.Id, EnumOrderingInQueryAnalyzer.DiagnosticId, StringComparison.Ordinal));
        diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).Should().OnlyContain(line => line == 12);
    }
}
