using System.Reflection;
using AwesomeAssertions;
using Humans.Agent.Contracts;
using Humans.Agent.Mcp;
using Humans.Base.Authorization;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using NodaTime;
using NSubstitute;

namespace Humans.Agent.Tests;

public sealed class AgentConversationsToolTests
{
    private static readonly Instant Start = Instant.FromUtc(2026, 12, 1, 10, 0);

    private readonly IAgentTranscriptRead _agent = Substitute.For<IAgentTranscriptRead>();

    [HumansFact]
    public void Tool_AnyCaller_NeedsBoardOrAdmin() =>
        typeof(AgentConversationsTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(PolicyNames.BoardOrAdmin);

    [HumansFact]
    public async Task List_SeveralQuestions_ShowsTheLast()
    {
        var conversation = Conversation(
            Message(AgentRole.User, "How do I sign up?", 0),
            Message(AgentRole.Assistant, "On the Shifts page.", 1),
            Message(AgentRole.User, "And how do I cancel?", 2),
            Message(AgentRole.Assistant, "I don't know.", 3));
        _agent.ListConversationsWithMessagesAsync(false, false, null, 200, 0, Arg.Any<CancellationToken>())
            .Returns([conversation]);

        var rows = await Tool().ListAsync(limit: 500, skip: -3, ct: Xunit.TestContext.Current.CancellationToken);

        rows.Should().ContainSingle().Which.Question.Should().Be("And how do I cancel?");
    }

    [HumansFact]
    public async Task Get_Conversation_ListsMessagesInOrder()
    {
        var conversation = Conversation(
            Message(AgentRole.Assistant, "On the Shifts page.", 1),
            Message(AgentRole.User, "How do I sign up?", 0));
        _agent.GetConversationForAdminAsync(conversation.Id, Arg.Any<CancellationToken>()).Returns(conversation);

        var view = await Tool().GetAsync(conversation.Id, Xunit.TestContext.Current.CancellationToken);

        view!.Messages.Select(m => m.Role).Should().Equal("User", "Assistant");
    }

    [HumansFact]
    public async Task Get_Unknown_ReturnsNull() =>
        (await Tool().GetAsync(Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken)).Should().BeNull();

    private AgentConversationsTool Tool()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        return new AgentConversationsTool(_agent, users);
    }

    private static AgentConversationTranscriptSnapshot Conversation(params AgentMessageSnapshot[] messages) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "en", Start, Start + Duration.FromMinutes(messages.Length), messages.Length, messages);

    private static AgentMessageSnapshot Message(AgentRole role, string content, int minute) =>
        new(Guid.NewGuid(), role, content, Start + Duration.FromMinutes(minute), 0, 0, 0, "model", 0, [], null, null);
}
