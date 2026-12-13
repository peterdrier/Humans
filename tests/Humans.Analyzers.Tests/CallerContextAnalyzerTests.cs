using AwesomeAssertions;
using Xunit;

namespace Humans.Analyzers.Tests;

public class CallerContextAnalyzerTests
{
    // The marker attribute and ISystemCallerScope are the production files, so a renamed type fails here.
    private static readonly string Referenced = "using System;\n"
        + Production("InternalContractAttribute.cs")
        + Production("ISystemCallerScope.cs")
        + """
        namespace Microsoft.AspNetCore.Mvc
        {
            public abstract class ControllerBase { }
            public abstract class ViewComponent { }
        }

        namespace Microsoft.AspNetCore.Authorization
        {
            public interface IAuthorizationService { }
        }

        namespace Humans.Base.Interfaces
        {
            public interface IApplicationService { }
            public interface IFanout { }
        }

        namespace Humans.Base.Hosting
        {
            public abstract class PolledGaugeService(Humans.Base.Authorization.ISystemCallerScope systemCaller) { }
        }

        namespace ModelContextProtocol.Server
        {
            public sealed class McpServerToolTypeAttribute : System.Attribute { }
        }

        namespace Humans.Things
        {
            public interface IThingService : Humans.Base.Interfaces.IApplicationService
            {
                void Rename(System.Guid thingId, string name, System.Guid actorUserId);
                void Archive(System.Guid thingId, System.Security.Claims.ClaimsPrincipal user);
                void Show(System.Guid thingId);
            }

            [Humans.Base.Attributes.InternalContract]
            public interface IThingFeed
            {
                void LoadAll();
            }

            public interface IThingContributor : Humans.Base.Interfaces.IFanout
            {
                void Contribute();
            }
        }
        """;

    private static string Production(string fileName)
    {
        using var stream = typeof(CallerContextAnalyzerTests).Assembly
            .GetManifestResourceStream("ProductionAttributes." + fileName)!;
        using var reader = new StreamReader(stream);

        // A file-scoped namespace cannot share a text with the stubs: turn it into a block.
        var text = reader.ReadToEnd();
        var start = text.IndexOf("namespace ", StringComparison.Ordinal);
        var end = text.IndexOf(';', start);
        return text[..end] + " {" + text[(end + 1)..] + "\n}\n";
    }

    private static async Task<string[]> RunAsync(string source, string? baseline = null)
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new CallerContextAnalyzer(), "Humans.Things", source, Referenced,
            additionalFile: baseline is null ? null : (CallerContextAnalyzer.BaselineFileName, baseline));
        return diagnostics.Select(d => d.Id).ToArray();
    }

    private static string Controller(string body) => $$"""
        namespace Humans.Things.Controllers
        {
            public sealed class ThingController(Humans.Things.IThingService things, Humans.Things.IThingFeed feed)
                : Microsoft.AspNetCore.Mvc.ControllerBase
            {
                public void Act() { {{body}} }
            }
        }
        """;

    [HumansFact]
    public async Task Controller_PassesActorId_IsReported()
    {
        (await RunAsync(Controller("things.Rename(System.Guid.Empty, \"x\", System.Guid.Empty);")))
            .Should().Equal(CallerContextAnalyzer.ActorParameterId);
    }

    [HumansFact]
    public async Task Controller_PassesPrincipal_IsReported()
    {
        (await RunAsync(Controller("things.Archive(System.Guid.Empty, null!);")))
            .Should().Equal(CallerContextAnalyzer.ActorParameterId);
    }

    [HumansFact]
    public async Task Controller_NoActor_IsClean()
    {
        (await RunAsync(Controller("things.Show(System.Guid.Empty);"))).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Service_PassesActorId_IsClean()
    {
        const string source = """
            namespace Humans.Things
            {
                public sealed class Mover(IThingService things)
                {
                    public void Move() => things.Rename(System.Guid.Empty, "x", System.Guid.Empty);
                }
            }
            """;

        (await RunAsync(source)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Controller_CallsMarkedContract_IsReported()
    {
        (await RunAsync(Controller("feed.LoadAll();"))).Should().Equal(CallerContextAnalyzer.InternalContractId);
    }

    [HumansFact]
    public async Task McpTool_CallsFanoutContract_IsReported()
    {
        const string source = """
            namespace Humans.Things.Mcp
            {
                [ModelContextProtocol.Server.McpServerToolType]
                public sealed class ThingTool(Humans.Things.IThingContributor contributor)
                {
                    public void Run() => contributor.Contribute();
                }
            }
            """;

        (await RunAsync(source)).Should().Equal(CallerContextAnalyzer.InternalContractId);
    }

    // A service that also implements a fanout contract: only the fanout's own methods are internal.
    [HumansFact]
    public async Task Controller_ServiceSharingFanoutClass_IsClean()
    {
        const string source = """
            namespace Humans.Things
            {
                public interface IThingManagement : IThingService, IThingContributor { void Close(); }

                public sealed class ThingPageController(IThingManagement things) : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    public void Act() => things.Close();
                }
            }
            """;

        (await RunAsync(source)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Baseline_ListedCall_IsSuppressed()
    {
        const string line = "HUM0049 Humans.Things.Controllers.ThingController: IThingService.Rename";

        (await RunAsync(Controller("things.Rename(System.Guid.Empty, \"x\", System.Guid.Empty);"), line))
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task Baseline_FixedCall_IsStale()
    {
        const string line = "HUM0049 Humans.Things.Controllers.ThingController: IThingService.Rename";

        (await RunAsync(Controller("things.Show(System.Guid.Empty);"), line))
            .Should().Equal(CallerContextAnalyzer.StaleBaselineId);
    }

    [HumansFact]
    public async Task Service_InjectsAuthorizationService_IsReported()
    {
        const string source = """
            namespace Humans.Things
            {
                public sealed class ThingService(Microsoft.AspNetCore.Authorization.IAuthorizationService auth)
                    : Humans.Base.Interfaces.IApplicationService { }
            }
            """;

        (await RunAsync(source)).Should().Equal(CallerContextAnalyzer.AuthorizationServiceId);
    }

    [HumansTheory]
    [InlineData("Humans.Things", "ThingJob", "", true)]
    [InlineData("Humans.Cron.Services", "CronRunner", "", false)]
    [InlineData("Humans.Things", "ThingGauge", ": Humans.Base.Hosting.PolledGaugeService(systemCaller)", false)]
    public async Task SystemCallerScope_OutsideAllowList_IsReported(string ns, string type, string baseType, bool reported)
    {
        var source = $$"""
            namespace {{ns}}
            {
                public sealed class {{type}}(Humans.Base.Authorization.ISystemCallerScope systemCaller) {{baseType}} { }
            }
            """;

        (await RunAsync(source)).Should().Equal(reported ? [CallerContextAnalyzer.SystemCallerId] : []);
    }
}
