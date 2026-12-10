using AwesomeAssertions;
using Humans.Google.Services;

namespace Humans.Google.Tests;

public sealed class GoogleGroupKeyHelperTests
{
    [HumansFact]
    public void TryGetGroupKey_PrefersTeamEmail()
    {
        GoogleGroupKeyHelper.TryGetGroupKey("group-id",
                "https://groups.google.com/a/nobodies.team/g/from-url", "from-team@nobodies.team")
            .Should().Be("from-team@nobodies.team");
    }

    [HumansFact]
    public void TryGetGroupKey_DerivesEmailFromUrl()
    {
        GoogleGroupKeyHelper.TryGetGroupKey("group-id", "https://groups.google.com/a/nobodies.team/g/from-url")
            .Should().Be("from-url@nobodies.team");
    }

    [HumansFact]
    public void TryGetGroupKey_NoDomain_UsesConfiguredFallback()
    {
        GoogleGroupKeyHelper.TryGetGroupKey("numeric-group-id",
                "https://groups.google.com/g/from-url", configuredDomain: "nobodies.team")
            .Should().Be("from-url@nobodies.team");
    }

    [HumansFact]
    public void TryGetGroupKey_FallsBackToEmailGoogleId()
    {
        GoogleGroupKeyHelper.TryGetGroupKey("legacy@nobodies.team", url: null)
            .Should().Be("legacy@nobodies.team");
    }
}
