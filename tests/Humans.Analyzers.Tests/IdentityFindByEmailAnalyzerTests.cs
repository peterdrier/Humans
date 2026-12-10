using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class IdentityFindByEmailAnalyzerTests
{
    private const string Stub = """
                                namespace Humans.Users.Contracts
                                {
                                    public class User { }
                                }

                                namespace Microsoft.AspNetCore.Identity
                                {
                                    public class UserManager<TUser> where TUser : class
                                    {
                                        public System.Threading.Tasks.Task<TUser?> FindByEmailAsync(string email) =>
                                            System.Threading.Tasks.Task.FromResult<TUser?>(null);
                                        public System.Threading.Tasks.Task<TUser?> FindByNameAsync(string name) =>
                                            System.Threading.Tasks.Task.FromResult<TUser?>(null);
                                        public System.Threading.Tasks.Task<TUser?> FindByIdAsync(string id) =>
                                            System.Threading.Tasks.Task.FromResult<TUser?>(null);
                                    }
                                }
                                """;

    private static bool IsHum0003(Microsoft.CodeAnalysis.Diagnostic d) => string.Equals(d.Id, IdentityFindByEmailAnalyzer.DiagnosticId, StringComparison.Ordinal);

    [HumansFact]
    public async Task Analyze_FindByEmail_Fires()
    {
        var source = Stub + """

                            namespace Some.App.Code
                            {
                                public class Caller
                                {
                                    public async System.Threading.Tasks.Task Run(
                                        Microsoft.AspNetCore.Identity.UserManager<Humans.Users.Contracts.User> mgr)
                                    {
                                        var u = await mgr.FindByEmailAsync("x@y");
                                    }
                                }
                            }
                            """;

        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new IdentityFindByEmailAnalyzer(),
            "Humans.Application",
            source);

        diagnostics.Should().ContainSingle(d => IsHum0003(d));
    }

    [HumansFact]
    public async Task Analyze_FindByName_Fires()
    {
        var source = Stub + """

                            namespace Some.Web.Code
                            {
                                public class Caller
                                {
                                    public async System.Threading.Tasks.Task Run(
                                        Microsoft.AspNetCore.Identity.UserManager<Humans.Users.Contracts.User> mgr)
                                    {
                                        var u = await mgr.FindByNameAsync("alice");
                                    }
                                }
                            }
                            """;

        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new IdentityFindByEmailAnalyzer(),
            "Humans.Web",
            source);

        diagnostics.Should().ContainSingle(d => IsHum0003(d));
    }

    [HumansFact]
    public async Task Analyze_FindById_IsSilent()
    {
        var source = Stub + """

                            namespace Some.App.Code
                            {
                                public class Caller
                                {
                                    public async System.Threading.Tasks.Task Run(
                                        Microsoft.AspNetCore.Identity.UserManager<Humans.Users.Contracts.User> mgr)
                                    {
                                        var u = await mgr.FindByIdAsync("123");
                                    }
                                }
                            }
                            """;

        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new IdentityFindByEmailAnalyzer(),
            "Humans.Application",
            source);

        diagnostics.Should().BeEmpty();
    }
}
