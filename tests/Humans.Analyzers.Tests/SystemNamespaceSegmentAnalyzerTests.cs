using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class SystemNamespaceSegmentAnalyzerTests
{
    private static Task<System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> RunAsync(string source) =>
        AnalyzerTestHarness.RunAsync(new SystemNamespaceSegmentAnalyzer(), "Humans.Settings", source);

    [HumansFact]
    public async Task Analyze_InnerSystemSegment_Fires()
    {
        var diagnostics = await RunAsync("""
            namespace Humans.Settings.Data.Configurations.System;

            internal sealed class SettingConfiguration;
            """);

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be(SystemNamespaceSegmentAnalyzer.DiagnosticId);
    }

    [HumansFact]
    public async Task Analyze_SystemSettingsSegment_Ignored()
    {
        var diagnostics = await RunAsync("""
            namespace Humans.Settings.Data.Configurations.SystemSettings
            {
                internal sealed class SettingConfiguration;
            }
            """);

        diagnostics.Should().BeEmpty();
    }
}
