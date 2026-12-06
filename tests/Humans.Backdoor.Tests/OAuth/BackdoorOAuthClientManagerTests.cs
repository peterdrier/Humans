using AwesomeAssertions;
using Humans.Backdoor.OAuth;
using Xunit;

namespace Humans.Backdoor.Tests.OAuth;

public class BackdoorOAuthClientManagerTests
{
    [HumansTheory]
    [InlineData("http://127.0.0.1:61234/other")]
    [InlineData("http://localhost.evil.example:61234/callback")]
    [InlineData("https://claude.ai/api/mcp/auth_callback/x")]
    public void Matches_NotARegisteredAddress_ReturnsFalse(string requested) =>
        BackdoorOAuthClientManager.Matches(["http://127.0.0.1/callback", "https://claude.ai/api/mcp/auth_callback"], requested)
            .Should().BeFalse();
}
