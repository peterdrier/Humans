using AwesomeAssertions;
using Humans.Issues.Contracts;
using Humans.Issues.Mcp;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Issues.Tests.Mcp;

public sealed class IssuesToolTests
{
    private readonly IIssueTriage _issues = Substitute.For<IIssueTriage>();

    [HumansFact]
    public async Task Get_OutOfReach_ReturnsNothing()
    {
        var id = Guid.NewGuid();

        var result = await new IssuesTool(_issues, Substitute.For<IUserService>()).GetAsync(id);

        result.Should().BeNull();
        await _issues.DidNotReceiveWithAnyArgs().GetThreadAsync(default, default);
    }
}
