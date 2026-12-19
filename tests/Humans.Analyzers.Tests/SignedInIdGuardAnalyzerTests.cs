using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class SignedInIdGuardAnalyzerTests
{
    private const string Source = """
        using System;
        using Microsoft.AspNetCore.Authorization;

        namespace Microsoft.AspNetCore.Authorization
        {
            public sealed class AllowAnonymousAttribute : Attribute { }
        }

        namespace Humans.Base.Controllers
        {
            public abstract class HumansControllerBase
            {
                protected Guid CurrentUserId => Guid.Empty;
                protected Guid? GetCurrentUserId() => null;
            }

            public abstract class ApiControllerBase
            {
                protected Guid? GetCurrentUserId() => null;
            }
        }

        namespace Humans.Teams.Controllers
        {
            using Humans.Base.Controllers;

            internal sealed class TeamController : HumansControllerBase
            {
                public bool Guarded() { if (GetCurrentUserId() is not { } id) return false; return id != Guid.Empty; }
                public Guid? Passed() => GetCurrentUserId();
                public Func<Guid?> InLambda() => () => this.GetCurrentUserId();
                public Guid Direct() => CurrentUserId;
                [AllowAnonymous] public bool Visitor() => GetCurrentUserId() is null;
            }

            [AllowAnonymous]
            internal sealed class PublicTeamController : HumansControllerBase
            {
                public bool Visitor() => GetCurrentUserId() is null;
            }

            internal sealed class TeamApiController : ApiControllerBase
            {
                public bool Caller() => GetCurrentUserId() is null;
            }
        }
        """;

    [HumansFact]
    public async Task Analyze_NullableIdBehindAuthorize_Fires()
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(new SignedInIdGuardAnalyzer(), "Humans.Teams", Source);

        diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).Should().BeEquivalentTo([28, 29, 30]);
    }
}
