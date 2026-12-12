using System.Net;
using System.Text;
using AwesomeAssertions;
using Humans.Backdoor.OAuth;
using Xunit;

namespace Humans.Backdoor.Tests.OAuth;

public class BackdoorClientMetadataReaderTests
{
    private const string ClaudeId = "https://claude.ai/oauth/mcp-oauth-client-metadata";

    [HumansFact]
    public void Parse_ClaudeDocument_NamesClientByHost()
    {
        var client = Parse(ClaudeId, $$"""{"client_id":"{{ClaudeId}}","client_name":"Totally Humans","redirect_uris":["https://claude.ai/api/mcp/auth_callback"],"token_endpoint_auth_method":"none"}""");

        client!.ClientName.Should().Be("claude.ai");
        client.RedirectUris.Should().Equal("https://claude.ai/api/mcp/auth_callback");
    }

    [HumansFact]
    public void Parse_ClientIdOfAnotherAddress_ReturnsNull() =>
        Parse(ClaudeId, """{"client_id":"https://evil.example/c","redirect_uris":["https://evil.example/cb"]}""")
            .Should().BeNull();

    [HumansFact]
    public void Parse_SecretAuthMethod_ReturnsNull() =>
        Parse(ClaudeId, $$"""{"client_id":"{{ClaudeId}}","redirect_uris":["https://claude.ai/cb"],"token_endpoint_auth_method":"client_secret_basic"}""")
            .Should().BeNull();

    [HumansTheory]
    [InlineData("humans-claude")]
    [InlineData("http://tools.example/c")]
    [InlineData("https://tools.example/")]
    [InlineData("https://tools.example:8443/c")]
    [InlineData("https://127.0.0.1/c")]
    [InlineData("https://tools.example/a-path-long-enough-to-overflow-the-hundred-character-client-id-column-in-humans")]
    public void IsMetadataAddress_WrongShape_ReturnsFalse(string clientId) =>
        BackdoorClientMetadataReader.IsMetadataAddress(clientId, out _).Should().BeFalse();

    [HumansTheory]
    [InlineData("10.1.2.3")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.20.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void IsPublic_PrivateAddress_ReturnsFalse(string address) =>
        BackdoorClientMetadataReader.IsPublic(IPAddress.Parse(address)).Should().BeFalse();

    [HumansFact]
    public void IsPublic_InternetAddress_ReturnsTrue() =>
        BackdoorClientMetadataReader.IsPublic(IPAddress.Parse("160.79.104.10")).Should().BeTrue();

    private static BackdoorOAuthClient? Parse(string clientId, string json) =>
        BackdoorClientMetadataReader.Parse(clientId, Encoding.UTF8.GetBytes(json));
}
