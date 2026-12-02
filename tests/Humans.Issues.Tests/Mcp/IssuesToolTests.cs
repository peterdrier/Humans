using System.Security.Claims;
using AwesomeAssertions;
using Humans.Issues.Contracts;
using Humans.Issues.Mcp;
using Humans.Users.Contracts;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;

namespace Humans.Issues.Tests.Mcp;

public sealed class IssuesToolTests
{
    private readonly IIssueTriage _issues = Substitute.For<IIssueTriage>();
    private readonly Guid _userId = Guid.NewGuid();

    [HumansFact]
    public async Task Get_OutOfReach_AsksAsCaller()
    {
        var id = Guid.NewGuid();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, _userId.ToString()), new Claim(ClaimTypes.Role, "CampsAdmin")], "test"));

        var result = await new IssuesTool(_issues, Substitute.For<IUserService>())
            .GetAsync(Context(user), id, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeNull();
        await _issues.Received(1).GetIssueByIdAsync(
            id, Arg.Is<IssueViewer>(v => v.UserId == _userId && v.Roles.SequenceEqual(new[] { "CampsAdmin" })),
            Arg.Any<CancellationToken>());
        await _issues.DidNotReceiveWithAnyArgs().GetThreadAsync(default, default!, default);
    }

    private static RequestContext<CallToolRequestParams> Context(ClaimsPrincipal user) =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" }) { User = user };
}
