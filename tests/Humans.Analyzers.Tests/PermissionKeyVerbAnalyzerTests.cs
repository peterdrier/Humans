using AwesomeAssertions;
using Xunit;

namespace Humans.Analyzers.Tests;

public class PermissionKeyVerbAnalyzerTests
{
    private const string Contract = """
        namespace Humans.Permissions.Contracts
        {
            public sealed record Permission(string Key, string Title);
        }

        """;

    private static Task<System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> RunAsync(string source) =>
        AnalyzerTestHarness.RunAsync(new PermissionKeyVerbAnalyzer(), "Humans.Shifts", source, referencedSource: Contract);

    [HumansTheory]
    [InlineData("Shifts.Approve")]
    [InlineData("Shifts.manage")]
    [InlineData("Shifts")]
    [InlineData("Teams.EarlyEntry.Manage")]
    public async Task Analyze_KeyOffTheLadder_Fires(string key)
    {
        var diagnostics = await RunAsync($$"""
            using Humans.Permissions.Contracts;

            namespace Humans.Shifts;

            internal static class Keys
            {
                public const string Key = "{{key}}";
                public static readonly Permission Declared = new(Key, "Title");
            }
            """);

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be(PermissionKeyVerbAnalyzer.DiagnosticId);
    }

    [HumansTheory]
    [InlineData("Shifts.View")]
    [InlineData("Shifts.Manage")]
    [InlineData("EarlyEntry.Admin")]
    public async Task Analyze_LadderVerb_Ignored(string key)
    {
        var diagnostics = await RunAsync($$"""
            using Humans.Permissions.Contracts;

            namespace Humans.Shifts;

            internal static class Keys
            {
                public static readonly Permission Declared = new Permission("{{key}}", "Title");
            }
            """);

        diagnostics.Should().BeEmpty();
    }
}
