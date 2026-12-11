using System.Security.Claims;
using AwesomeAssertions;
using Humans.Issues.Contracts;
using Humans.Issues.Mcp;
using Humans.Users.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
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
            .GetAsync(Context(user), id);

        result.Should().BeNull();
        await _issues.Received(1).GetIssueByIdAsync(
            id, Arg.Is<IssueViewer>(v => v.UserId == _userId && v.Roles.SequenceEqual(new[] { "CampsAdmin" })),
            Arg.Any<CancellationToken>());
        await _issues.DidNotReceiveWithAnyArgs().GetThreadAsync(default, default!, default);
    }

    [HumansFact]
    public async Task Update_NothingGiven_Fails()
    {
        var act = () => Tool().UpdateAsync(Context(Member()), Guid.NewGuid());

        (await act.Should().ThrowAsync<McpException>()).WithMessage("Nothing to change.");
    }

    [HumansFact]
    public async Task Update_OutOfReach_ChangesNothing()
    {
        var id = Guid.NewGuid();

        var result = await Tool().UpdateAsync(Context(Member()), id, comment: "hello", status: IssueStatus.Resolved);

        result.Should().BeNull();
        await _issues.DidNotReceiveWithAnyArgs().PostCommentAsync(default, default!, default, default!);
        await _issues.DidNotReceiveWithAnyArgs().UpdateStatusAsync(default, default!, default, default);
    }

    [HumansFact]
    public async Task Update_ReporterSetsStatus_Refused()
    {
        var id = Sees();
        _issues.UpdateStatusAsync(id, Arg.Any<IssueViewer>(), IssueStatus.Resolved, _userId, Arg.Any<CancellationToken>())
            .Returns(IssueMutationResult.Missing("Issue not found."));

        var act = () => Tool().UpdateAsync(Context(Member()), id, status: IssueStatus.Resolved);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not change this issue.");
    }

    [HumansFact]
    public async Task Update_CommentWithStatus_CommentsFirstAsCaller()
    {
        var id = Sees();
        _issues.PostCommentAsync(id, Arg.Any<IssueViewer>(), _userId, "Fixed.", false, Arg.Any<CancellationToken>())
            .Returns(new IssueCommentResult(new IssueCommentInfo(Guid.NewGuid(), "Fixed.", Instant.MinValue)));
        _issues.UpdateStatusAsync(id, Arg.Any<IssueViewer>(), IssueStatus.Resolved, _userId, Arg.Any<CancellationToken>())
            .Returns(IssueMutationResult.Success());

        var result = await Tool().UpdateAsync(Context(Member()), id, comment: "Fixed.", status: IssueStatus.Resolved);

        result.Should().NotBeNull();
        Received.InOrder(() =>
        {
            _ = _issues.PostCommentAsync(id, Arg.Any<IssueViewer>(), _userId, "Fixed.", false, Arg.Any<CancellationToken>());
            _ = _issues.UpdateStatusAsync(id, Arg.Any<IssueViewer>(), IssueStatus.Resolved, _userId, Arg.Any<CancellationToken>());
        });
    }

    [HumansFact]
    public async Task Update_GitHubZero_ClearsLink()
    {
        var id = Sees();
        _issues.SetGitHubIssueNumberAsync(id, Arg.Any<IssueViewer>(), null, _userId, Arg.Any<CancellationToken>())
            .Returns(IssueMutationResult.Success());

        await Tool().UpdateAsync(Context(Member()), id, gitHub: 0);

        await _issues.Received(1).SetGitHubIssueNumberAsync(id, Arg.Any<IssueViewer>(), null, _userId, Arg.Any<CancellationToken>());
    }

    private IssuesTool Tool()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        return new IssuesTool(_issues, users);
    }

    private ClaimsPrincipal Member() =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test"));

    /// <summary>An issue the caller can see.</summary>
    private Guid Sees()
    {
        var id = Guid.NewGuid();
        _issues.GetIssueByIdAsync(id, Arg.Any<IssueViewer>(), Arg.Any<CancellationToken>()).Returns(new IssueDetail(
            id, IssueStatus.Open, IssueCategory.Bug, null, "Title", "Description", null, null, null, null, _userId,
            null, null, null, null, Instant.MinValue, Instant.MinValue, null, 0));
        _issues.GetThreadAsync(id, Arg.Any<IssueViewer>(), Arg.Any<CancellationToken>()).Returns([]);
        return id;
    }

    private static RequestContext<CallToolRequestParams> Context(ClaimsPrincipal user) =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" }) { User = user };
}
