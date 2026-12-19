using Humans.Users.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Users.Authorization;
using Humans.Users.Services;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Authorization;
using NSubstitute;
using Xunit;

namespace Humans.Users.Tests.Authorization;

public sealed class UserEmailAuthorizationHandlerTests
{
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly UserEmailAuthorizationHandler _handler;

    public UserEmailAuthorizationHandlerTests()
    {
        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        _handler = new UserEmailAuthorizationHandler(new UsersCaller(_caller, _users, _roles));
    }

    [HumansTheory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public async Task SelfAccess_ResolvedActor_NeedsExactTarget(
        bool accountExists, bool targetIsSurvivor, bool edit)
    {
        var cookieId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var targetId = targetIsSurvivor ? survivorId : cookieId;
        _users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(accountExists
            ? UserInfo.Create(new User { Id = survivorId }, [], [], null)
            : null);

        var allowed = await EvaluateAsync(CreateUser(cookieId), targetId,
            edit ? UserEmailOperations.Edit : UserEmailOperations.View);

        allowed.Should().Be(accountExists && targetIsSurvivor);
    }

    public static TheoryData<string?, bool> UserEmailAuthorizationCases => new()
    {
        { null, true },
        { RoleNames.Admin, true },
        { UsersRoles.UsersAdmin, true },
        { RoleNames.Board, false },
        { "SomeOtherRole", false },
    };

    [HumansTheory]
    [MemberData(nameof(UserEmailAuthorizationCases))]
    public async Task EmailEdit_Scenarios_MatchExpectedAccess(
        string? actorRole,
        bool expected)
    {
        var actorId = Guid.NewGuid();
        var targetId = actorRole is null ? actorId : Guid.NewGuid();
        var user = actorRole is null
            ? CreateUser(actorId)
            : CreateUser(actorId, actorRole);

        var result = await EvaluateAsync(user, targetId);

        result.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(RoleNames.Board, true)]
    [InlineData(UsersRoles.UsersAdmin, true)]
    [InlineData("SomeOtherRole", false)]
    public async Task BoardMember_OtherMembersEmails_ViewsOnly(string actorRole, bool expected)
    {
        var user = CreateUser(Guid.NewGuid(), actorRole);

        var result = await EvaluateAsync(user, Guid.NewGuid(), UserEmailOperations.View);

        result.Should().Be(expected);
    }

    private async Task<bool> EvaluateAsync(
        ClaimsPrincipal user, Guid targetUserId, UserEmailOperationRequirement? requirement = null)
    {
        requirement ??= UserEmailOperations.Edit;
        var context = new AuthorizationHandlerContext([requirement], user, targetUserId);

        await _handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    private ClaimsPrincipal CreateUser(Guid userId, params string[] roles)
    {
        _caller.AsUser(userId);
        _roles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(roles.Contains(RoleNames.Admin));
        _roles.IsUserBoardMemberAsync(userId, Arg.Any<CancellationToken>()).Returns(roles.Contains(RoleNames.Board));
        _roles.HasActiveRoleAsync(userId, UsersRoles.UsersAdmin, Arg.Any<CancellationToken>())
            .Returns(roles.Contains(UsersRoles.UsersAdmin));
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, "test@example.com"),
        };
        foreach (var role in roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }
}
