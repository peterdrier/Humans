using AwesomeAssertions;
using Microsoft.CodeAnalysis;

namespace Humans.Analyzers.Tests;

/// <summary>
/// Tests pin "today" via <see cref="ExpiresOnAnalyzer.TodayOverride"/> so the
/// suite is deterministic across machines and dates. Each test restores the
/// override in a try/finally.
/// </summary>
public class ExpiresOnAnalyzerTests
{
    private const string AttributeStub = """
                                         namespace Humans.Base.Attributes
                                         {
                                             [System.AttributeUsage(System.AttributeTargets.All)]
                                             public sealed class ExpiresOnAttribute : System.Attribute
                                             {
                                                 public ExpiresOnAttribute(string date, int graceDays = 7, string? reason = null)
                                                 {
                                                     Date = date;
                                                     GraceDays = graceDays;
                                                     Reason = reason;
                                                 }
                                                 public string Date { get; }
                                                 public int GraceDays { get; }
                                                 public string? Reason { get; }
                                             }
                                         }
                                         """;

    private const string SampleSource = AttributeStub + """

                                                        namespace Sample
                                                        {
                                                            using Humans.Base.Attributes;

                                                            public class Container
                                                            {
                                                                [ExpiresOn("2026-05-26", 7, "use NewMethod instead")]
                                                                public int Foo { get; set; }

                                                                public void NewMethod() { }
                                                            }

                                                            public class Caller
                                                            {
                                                                public int Read(Container c) => c.Foo;
                                                                public void Write(Container c) => c.Foo = 1;
                                                            }
                                                        }
                                                        """;

    private static bool IsUsage(Diagnostic d) => string.Equals(d.Id, ExpiresOnAnalyzer.UsageDiagnosticId, StringComparison.Ordinal);

    private static bool IsDeclaration(Diagnostic d) => string.Equals(d.Id, ExpiresOnAnalyzer.DeclarationDiagnosticId, StringComparison.Ordinal);

    private static async Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> RunAtAsync(
        DateTime today,
        string source = SampleSource)
    {
        ExpiresOnAnalyzer.TodayOverride = () => today;
        try
        {
            return await AnalyzerTestHarness.RunAsync(
                new ExpiresOnAnalyzer(),
                "Humans.Application",
                source);
        }
        finally
        {
            ExpiresOnAnalyzer.TodayOverride = null;
        }
    }

    [HumansFact]
    public async Task Analyze_BeforeDate_OnlyCallersWarn()
    {
        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 12));

        var usage = diagnostics.Where(IsUsage).ToArray();
        usage.Should().HaveCount(2, "both Read and Write reference Foo");
        usage.Should().AllSatisfy(d => d.Severity.Should().Be(DiagnosticSeverity.Warning));

        diagnostics.Where(IsDeclaration).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_OnDate_CallersErrorDeclarationWarns()
    {
        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 26));

        diagnostics.Where(IsUsage).Should().AllSatisfy(d =>
            d.Severity.Should().Be(DiagnosticSeverity.Error));

        var decl = diagnostics.Where(IsDeclaration).ToArray();
        decl.Should().ContainSingle();
        decl[0].Severity.Should().Be(DiagnosticSeverity.Warning);
    }

    [HumansFact]
    public async Task Analyze_WithinGraceWindow_DeclarationWarns()
    {
        var diagnostics = await RunAtAsync(new DateTime(2026, 6, 1));

        var decl = diagnostics.Where(IsDeclaration).ToArray();
        decl.Should().ContainSingle();
        decl[0].Severity.Should().Be(DiagnosticSeverity.Warning);
    }

    [HumansFact]
    public async Task Analyze_AfterGraceWindow_DeclarationErrors()
    {
        var diagnostics = await RunAtAsync(new DateTime(2026, 6, 3));

        var decl = diagnostics.Where(IsDeclaration).ToArray();
        decl.Should().ContainSingle();
        decl[0].Severity.Should().Be(DiagnosticSeverity.Error);

        diagnostics.Where(IsUsage).Should().AllSatisfy(d =>
            d.Severity.Should().Be(DiagnosticSeverity.Error));
    }

    [HumansFact]
    public async Task Analyze_CustomGraceDays_ExtendsWarningWindow()
    {
        var source = AttributeStub + """

                                     namespace Sample
                                     {
                                         using Humans.Base.Attributes;

                                         public class Container
                                         {
                                             [ExpiresOn("2026-05-26", graceDays: 30)]
                                             public void Old() { }
                                         }
                                     }
                                     """;

        var diagnostics = await RunAtAsync(new DateTime(2026, 6, 20), source);

        var decl = diagnostics.Where(IsDeclaration).ToArray();
        decl.Should().ContainSingle();
        decl[0].Severity.Should().Be(DiagnosticSeverity.Warning,
            "30-day grace covers 2026-05-26 through 2026-06-25");
    }

    [HumansFact]
    public async Task Analyze_ClassLevelAttribute_FlagsMemberUsage()
    {
        var source = AttributeStub + """

                                     namespace Sample
                                     {
                                         using Humans.Base.Attributes;

                                         [ExpiresOn("2026-05-26")]
                                         public class LegacyService
                                         {
                                             public void DoThing() { }
                                         }

                                         public class Caller
                                         {
                                             public void Use() => new LegacyService().DoThing();
                                         }
                                     }
                                     """;

        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 12), source);

        var usage = diagnostics.Where(IsUsage).ToArray();
        usage.Should().NotBeEmpty(
            "constructing or calling a member of an [ExpiresOn] class is a usage");
        usage.Should().AllSatisfy(d => d.Severity.Should().Be(DiagnosticSeverity.Warning));
    }

    [HumansFact]
    public async Task Analyze_NoAttribute_IsSilent()
    {
        var source = AttributeStub + """

                                     namespace Sample
                                     {
                                         public class Plain
                                         {
                                             public int Foo { get; set; }
                                         }

                                         public class Caller
                                         {
                                             public int Use(Plain p) => p.Foo;
                                         }
                                     }
                                     """;

        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 26), source);

        diagnostics.Where(d => IsUsage(d) || IsDeclaration(d)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_MalformedMemberAttribute_UsesClassAttribute()
    {
        // A malformed [ExpiresOn] on a member must not suppress a valid one
        // on its containing type — the loop should `continue`, not `return`.
        var source = AttributeStub + """

                                     namespace Sample
                                     {
                                         using Humans.Base.Attributes;

                                         [ExpiresOn("2026-05-26")]
                                         public class LegacyService
                                         {
                                             [ExpiresOn("not-a-date")]
                                             public void DoThing() { }
                                         }

                                         public class Caller
                                         {
                                             public void Use(LegacyService s) => s.DoThing();
                                         }
                                     }
                                     """;

        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 12), source);

        var usage = diagnostics.Where(IsUsage).ToArray();
        usage.Should().NotBeEmpty(
            "the class-level [ExpiresOn] is valid; the malformed member-level " +
            "attribute must not block its discovery");
        usage.Should().AllSatisfy(d => d.Severity.Should().Be(DiagnosticSeverity.Warning));
    }

    [HumansFact]
    public async Task Analyze_MalformedDate_IsSilent()
    {
        var source = AttributeStub + """

                                     namespace Sample
                                     {
                                         using Humans.Base.Attributes;

                                         public class Container
                                         {
                                             [ExpiresOn("not-a-date")]
                                             public void Old() { }
                                         }

                                         public class Caller
                                         {
                                             public void Use(Container c) => c.Old();
                                         }
                                     }
                                     """;

        var diagnostics = await RunAtAsync(new DateTime(2026, 5, 26), source);

        diagnostics.Where(d => IsUsage(d) || IsDeclaration(d)).Should().BeEmpty(
            "a malformed date is a no-op rather than a hard failure");
    }
}
