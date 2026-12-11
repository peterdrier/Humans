using AwesomeAssertions;
using Humans.Issues.Contracts;
using Humans.Issues.Mcp;
using Humans.Users.Contracts;
using ModelContextProtocol;
using NodaTime;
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

    [HumansFact]
    public async Task Update_NothingGiven_Fails()
    {
        var act = () => Tool().UpdateAsync(Guid.NewGuid());

        (await act.Should().ThrowAsync<McpException>()).WithMessage("Nothing to change.");
    }

    [HumansFact]
    public async Task Update_OutOfReach_ChangesNothing()
    {
        var result = await Tool().UpdateAsync(Guid.NewGuid(), comment: "hello", status: IssueStatus.Resolved);

        result.Should().BeNull();
        await _issues.DidNotReceiveWithAnyArgs().PostCommentAsync(default, default!);
        await _issues.DidNotReceiveWithAnyArgs().UpdateStatusAsync(default, default);
    }

    [HumansFact]
    public async Task Update_ReporterSetsStatus_Refused()
    {
        var id = Sees();
        _issues.UpdateStatusAsync(id, IssueStatus.Resolved, Arg.Any<CancellationToken>())
            .Returns(IssueMutationResult.Missing("Issue not found."));

        var act = () => Tool().UpdateAsync(id, status: IssueStatus.Resolved);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not change this issue.");
    }

    [HumansFact]
    public async Task Update_CommentWithStatus_CommentsFirst()
    {
        var id = Sees();
        _issues.PostCommentAsync(id, "Fixed.", false, Arg.Any<CancellationToken>())
            .Returns(new IssueCommentResult(new IssueCommentInfo(Guid.NewGuid(), "Fixed.", Instant.MinValue)));
        _issues.UpdateStatusAsync(id, IssueStatus.Resolved, Arg.Any<CancellationToken>())
            .Returns(IssueMutationResult.Success());

        var result = await Tool().UpdateAsync(id, comment: "Fixed.", status: IssueStatus.Resolved);

        result.Should().NotBeNull();
        Received.InOrder(() =>
        {
            _ = _issues.PostCommentAsync(id, "Fixed.", false, Arg.Any<CancellationToken>());
            _ = _issues.UpdateStatusAsync(id, IssueStatus.Resolved, Arg.Any<CancellationToken>());
        });
    }

    [HumansFact]
    public async Task Update_GitHubZero_ClearsLink()
    {
        var id = Sees();
        _issues.SetGitHubIssueNumberAsync(id, null, Arg.Any<CancellationToken>()).Returns(IssueMutationResult.Success());

        await Tool().UpdateAsync(id, gitHub: 0);

        await _issues.Received(1).SetGitHubIssueNumberAsync(id, null, Arg.Any<CancellationToken>());
    }

    private IssuesTool Tool()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        return new IssuesTool(_issues, users);
    }

    /// <summary>An issue the caller can see.</summary>
    private Guid Sees()
    {
        var id = Guid.NewGuid();
        _issues.GetIssueByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new IssueDetail(
            id, IssueStatus.Open, IssueCategory.Bug, null, "Title", "Description", null, null, null, null, Guid.NewGuid(),
            null, null, null, null, Instant.MinValue, Instant.MinValue, null, 0));
        _issues.GetThreadAsync(id, Arg.Any<CancellationToken>()).Returns([]);
        return id;
    }
}
