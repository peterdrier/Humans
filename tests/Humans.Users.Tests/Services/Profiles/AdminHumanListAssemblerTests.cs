using AwesomeAssertions;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Humans.Users.Contracts;
using NodaTime;
using Xunit;
using Humans.Users.Services;

namespace Humans.Users.Tests.Services.Profiles;

public class AdminHumanListAssemblerTests
{
    private static readonly IReadOnlyDictionary<Guid, string> NoEmails = new Dictionary<Guid, string>();

    private static UserInfo Build(
        UserState state = UserState.Active,
        string displayName = "Burner",
        string email = "user@example.com")
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            State = state,
        };

        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
        };

        return UserInfoFactory.Create(user, [], [], profile, [], [], []);
    }

    private static UserState StateOf(UserInfo u) =>
        AdminHumanListAssembler.Assemble([u], NoEmails, null, statusFilter: null)
            .Single().State;

    [HumansFact]
    public async Task Tiles_RejectedProfile_ExcludesItFromActiveHumans()
    {
        var users = Substitute.For<IUserService>();
        var clock = Substitute.For<IClock>();
        clock.GetCurrentInstant().Returns(Instant.FromUtc(2026, 1, 2, 0, 1));
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns([
            Build() with { CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 1) }, Build(UserState.Rejected)]);
        using var services = new ServiceCollection().AddSingleton(users).AddSingleton(clock).BuildServiceProvider();
        var tile = ((ISectionAdminTiles)new Section()).Tiles()
            .Single(t => string.Equals(t.Policy, UsersPolicies.Read, StringComparison.Ordinal));

        var value = await tile.Value!(services, CancellationToken.None);

        value!.Display.Should().Be("1");
        value.Secondary.Should().Be("1 new account in 24h");
    }

    [HumansFact]
    public void Tiles_HumansTools_CarryTheirDestinationPolicies()
    {
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single(t => string.Equals(t.Key, "users.profiles", StringComparison.Ordinal));

        tile.Tools.Select(tool => (tool.Label, tool.Controller, tool.Action, tool.Policy)).Should().Equal(
            ("Find a human", "UsersAdmin", "AdminList", UsersPolicies.Read),
            ("Roles", "SystemRoles", "Roles", UsersPolicies.Read));
    }

    [HumansTheory]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Merged)]
    [InlineData(UserState.Deleted)]
    public void Assemble_Row_TakesStateFromUser(UserState state)
        => StateOf(Build(state)).Should().Be(state);

    [HumansTheory]
    [InlineData("bare", UserState.Bare)]
    [InlineData("active", UserState.Active)]
    [InlineData("suspended", UserState.Suspended)]
    [InlineData("suspended", UserState.AdminSuspended)]
    [InlineData("adminsuspended", UserState.AdminSuspended)]
    [InlineData("rejected", UserState.Rejected)]
    [InlineData("deleting", UserState.DeletePending)]
    [InlineData("deletepending", UserState.DeletePending)]
    [InlineData("merged", UserState.Merged)]
    [InlineData("deleted", UserState.Deleted)]
    public void Assemble_StatusFilter_MatchesUserState(string filter, UserState state)
    {
        var keep = Build(state);
        var drop = Build(UserState.Active == state ? UserState.Bare : UserState.Active);

        var rows = AdminHumanListAssembler.Assemble(
            [keep, drop], NoEmails, searchUserIds: null, statusFilter: filter);

        rows.Should().ContainSingle()
            .Which.UserId.Should().Be(keep.Id);
    }

    [HumansFact]
    public void Assemble_NullFilter_ReturnsAllCandidates()
    {
        var users = new[] { Build(), Build(UserState.Bare), Build(UserState.Rejected) };

        var rows = AdminHumanListAssembler.Assemble(users, NoEmails, searchUserIds: null, statusFilter: null);

        rows.Should().HaveCount(3);
    }

    [HumansFact]
    public void Assemble_SearchUserIds_FilterBeforeStatus()
    {
        var keep = Build();
        var drop = Build();

        var rows = AdminHumanListAssembler.Assemble(
            [keep, drop], NoEmails, searchUserIds: new HashSet<Guid> { keep.Id }, statusFilter: null);

        rows.Should().ContainSingle().Which.UserId.Should().Be(keep.Id);
    }
}
