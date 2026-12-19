using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Permissions.Contracts;
using Humans.Base.Authorization;
using Humans.Surveys.Authorization;
using Humans.Surveys.Contracts;
using Humans.Surveys.Domain;
using Humans.Surveys.Services;
using Microsoft.AspNetCore.Authorization;
using Humans.Auth.Contracts;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Surveys.Tests.Authorization;

/// <summary>
/// Unit tests for <see cref="SurveyAuthorizationHandler"/> — the self-service approval gate's
/// per-survey ownership check. Direct GET/POST-by-id denial for a
/// non-owner without a survey-wide role is the load-bearing case here.
/// </summary>
public sealed class SurveyAuthorizationHandlerTests
{
    public enum OwnershipOperation
    {
        Edit,
        Submit,
        ViewResults,
        Preview,
    }

    public enum OwnershipAccount
    {
        Merged,
        Missing,
        Stranger,
    }

    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly Dictionary<Guid, HashSet<string>> _heldRoles = [];
    private readonly HashSet<(Guid UserId, string Key, Owner Owner)> _holdings = [];
    private readonly SurveyAuthorizationHandler _handler;

    public SurveyAuthorizationHandlerTests()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        _roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => Holds(call.Arg<Guid>(), RoleNames.Admin));
        _roles.IsUserBoardMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => Holds(call.Arg<Guid>(), RoleNames.Board));
        _roles.HasActiveRoleAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Holds(call.ArgAt<Guid>(0), call.ArgAt<string>(1)));
        _permissions.HasAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => _caller.UserId is { } id
                && _holdings.Contains((id, call.ArgAt<string>(0), call.ArgAt<Owner>(1))));
        _handler = new SurveyAuthorizationHandler(NewCaller(users));
    }

    private SurveysCaller NewCaller(IUserService users) => new(_caller, users, _roles, _permissions, []);

    private bool Holds(Guid userId, string role) => _heldRoles.TryGetValue(userId, out var held) && held.Contains(role);

    private static readonly Guid AuthorId = Guid.NewGuid();
    private static readonly Guid OtherUserId = Guid.NewGuid();

    [HumansTheory]
    [Xunit.InlineData(OwnershipOperation.Edit, OwnershipAccount.Merged)]
    [Xunit.InlineData(OwnershipOperation.Edit, OwnershipAccount.Missing)]
    [Xunit.InlineData(OwnershipOperation.Edit, OwnershipAccount.Stranger)]
    [Xunit.InlineData(OwnershipOperation.Submit, OwnershipAccount.Merged)]
    [Xunit.InlineData(OwnershipOperation.Submit, OwnershipAccount.Missing)]
    [Xunit.InlineData(OwnershipOperation.Submit, OwnershipAccount.Stranger)]
    [Xunit.InlineData(OwnershipOperation.ViewResults, OwnershipAccount.Merged)]
    [Xunit.InlineData(OwnershipOperation.ViewResults, OwnershipAccount.Missing)]
    [Xunit.InlineData(OwnershipOperation.ViewResults, OwnershipAccount.Stranger)]
    [Xunit.InlineData(OwnershipOperation.Preview, OwnershipAccount.Merged)]
    [Xunit.InlineData(OwnershipOperation.Preview, OwnershipAccount.Missing)]
    [Xunit.InlineData(OwnershipOperation.Preview, OwnershipAccount.Stranger)]
    public async Task Handle_CookieAccount_GrantsOnlyMergedSurvivor(OwnershipOperation operation, OwnershipAccount account)
    {
        var cookieId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            return new ValueTask<UserInfo?>(account == OwnershipAccount.Missing
                ? null : UserInfo.Create(new User { Id = survivorId }, [], [], null));
        });
        var handler = new SurveyAuthorizationHandler(NewCaller(users));
        var op = operation switch
        {
            OwnershipOperation.Edit => SurveyOperation.Edit,
            OwnershipOperation.Submit => SurveyOperation.Submit,
            OwnershipOperation.ViewResults => SurveyOperation.ViewResults,
            OwnershipOperation.Preview => SurveyOperation.Preview,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        var status = op == SurveyOperation.ViewResults ? SurveyStatus.Closed : SurveyStatus.Draft;
        var ownerId = account == OwnershipAccount.Stranger ? Guid.NewGuid() : survivorId;
        var requirement = new SurveyOperationRequirement(op);
        var user = account == OwnershipAccount.Missing
            ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString()),
                new Claim(ClaimTypes.Role, RoleNames.Admin)], "test")) : CreateUser(cookieId);
        var context = new AuthorizationHandlerContext([requirement], user, Detail(status, ownerId));
        SignIn(user);
        await handler.HandleAsync(context);
        context.HasSucceeded.Should().Be(account == OwnershipAccount.Merged);
    }

    [HumansFact]
    public async Task Edit_AuthorOwnDraft_IsAllowed()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Edit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Edit_AuthorPendingApproval_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.PendingApproval, AuthorId), SurveyOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Edit_NonOwner_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(OtherUserId), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(SurveysRoles.SurveysAdmin, true)]
    [Xunit.InlineData(RoleNames.Admin, true)]
    [Xunit.InlineData(RoleNames.Board, false)]
    public async Task Edit_AnyStatus_NeedsSurveysAdmin(string role, bool expected)
    {
        var result = await EvaluateAsync(
            CreateUserWithRole(role), Detail(SurveyStatus.PendingApproval, AuthorId), SurveyOperation.Edit);
        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task Submit_AuthorOwnDraft_IsAllowed()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Submit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submit_NonOwner_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(OtherUserId), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Submit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submit_AdminOnOthersDraft_IsDenied()
    {
        // Submit is author-only, regardless of any role also held.
        var result = await EvaluateAsync(
            CreateUserWithRole(RoleNames.Admin), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Submit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submit_AuthorPendingApproval_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.PendingApproval, AuthorId), SurveyOperation.Submit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task ViewResults_AuthorClosedSurvey_IsAllowed()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.Closed, AuthorId), SurveyOperation.ViewResults);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task ViewResults_AuthorBeforeClose_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.Open, AuthorId), SurveyOperation.ViewResults);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task ViewResults_NonOwnerClosedSurvey_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(OtherUserId), Detail(SurveyStatus.Closed, AuthorId), SurveyOperation.ViewResults);
        result.Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(SurveysRoles.SurveysAdmin)]
    [Xunit.InlineData(RoleNames.Admin)]
    [Xunit.InlineData(RoleNames.Board)]
    public async Task ViewResults_ReaderAnyStatus_IsAllowed(string role)
    {
        var result = await EvaluateAsync(
            CreateUserWithRole(role), Detail(SurveyStatus.Open, AuthorId), SurveyOperation.ViewResults);
        result.Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData(SurveysRoles.SurveysAdmin, true)]
    [Xunit.InlineData(RoleNames.Admin, true)]
    [Xunit.InlineData(RoleNames.Board, false)]
    public async Task Download_OthersResults_NeedsSurveysAdmin(string role, bool expected)
    {
        var result = await EvaluateAsync(
            CreateUserWithRole(role), Detail(SurveyStatus.Closed, AuthorId), SurveyOperation.ExportResults);
        result.Should().Be(expected);
    }

    [HumansTheory]
    [Xunit.InlineData(SurveyStatus.Closed, true)]
    [Xunit.InlineData(SurveyStatus.Open, false)]
    public async Task Download_AuthorClosedSurvey_IsAllowed(SurveyStatus status, bool expected)
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(status, AuthorId), SurveyOperation.ExportResults);
        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task Preview_AuthorAnyStatus_IsAllowed()
    {
        var result = await EvaluateAsync(CreateUser(AuthorId), Detail(SurveyStatus.PendingApproval, AuthorId), SurveyOperation.Preview);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Preview_NonOwner_IsDenied()
    {
        var result = await EvaluateAsync(CreateUser(OtherUserId), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Preview);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Preview_BoardAnySurvey_IsAllowed()
    {
        var result = await EvaluateAsync(
            CreateUserWithRole(RoleNames.Board), Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Preview);
        result.Should().BeTrue();
    }

    // What the permission engine answers on the group: a coordinator holds Manage and, by the ladder, View; a member
    // holds View, which reads the results, with names, once the survey closes; anyone else nothing.
    private static readonly string[] Coordinator = [SurveysPermissions.Manage, SurveysPermissions.View];
    private static readonly string[] Member = [SurveysPermissions.View];
    private static readonly string[] Outsider = [];

    public static Xunit.TheoryData<string[], SurveyStatus, string, bool> GroupCases => new()
    {
        { Coordinator, SurveyStatus.Draft, nameof(SurveyOperation.Edit), true },
        { Coordinator, SurveyStatus.Open, nameof(SurveyOperation.Edit), false },
        { Coordinator, SurveyStatus.Draft, nameof(SurveyOperation.Submit), true },
        { Coordinator, SurveyStatus.Draft, nameof(SurveyOperation.Preview), true },
        { Coordinator, SurveyStatus.Closed, nameof(SurveyOperation.ViewResults), true },
        { Coordinator, SurveyStatus.Open, nameof(SurveyOperation.ViewResults), false },
        { Coordinator, SurveyStatus.Closed, nameof(SurveyOperation.ExportResults), true },
        { Coordinator, SurveyStatus.Open, nameof(SurveyOperation.ExportResults), false },
        { Member, SurveyStatus.Draft, nameof(SurveyOperation.Edit), false },
        { Member, SurveyStatus.Draft, nameof(SurveyOperation.Submit), false },
        { Member, SurveyStatus.Draft, nameof(SurveyOperation.Preview), true },
        { Member, SurveyStatus.Open, nameof(SurveyOperation.Preview), true },
        { Member, SurveyStatus.Closed, nameof(SurveyOperation.Preview), true },
        { Member, SurveyStatus.Closed, nameof(SurveyOperation.ViewResults), true },
        { Member, SurveyStatus.Open, nameof(SurveyOperation.ViewResults), false },
        { Member, SurveyStatus.Open, nameof(SurveyOperation.ExportResults), false },
        { Member, SurveyStatus.Closed, nameof(SurveyOperation.ExportResults), false },
        { Outsider, SurveyStatus.Draft, nameof(SurveyOperation.Edit), false },
        { Outsider, SurveyStatus.Draft, nameof(SurveyOperation.Submit), false },
        { Outsider, SurveyStatus.Draft, nameof(SurveyOperation.Preview), false },
        { Outsider, SurveyStatus.Closed, nameof(SurveyOperation.ViewResults), false },
        { Outsider, SurveyStatus.Closed, nameof(SurveyOperation.ExportResults), false },
    };

    [HumansTheory]
    [Xunit.MemberData(nameof(GroupCases))]
    public async Task GroupSurvey_FollowsTheHoldingOnTheGroup(
        string[] held, SurveyStatus status, string operation, bool expected)
    {
        var group = Guid.NewGuid();
        foreach (var key in held)
            HoldOnGroup(OtherUserId, key, group);

        var result = await EvaluateAsync(CreateUser(OtherUserId), Detail(status, AuthorId, group), Enum.Parse<SurveyOperation>(operation));

        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task GroupSurvey_HoldingOnAnotherGroup_IsDenied()
    {
        HoldOnGroup(OtherUserId, SurveysPermissions.Manage, Guid.NewGuid());
        HoldOnGroup(OtherUserId, SurveysPermissions.View, Guid.NewGuid());

        var result = await EvaluateAsync(
            CreateUser(OtherUserId), Detail(SurveyStatus.Draft, AuthorId, Guid.NewGuid()), SurveyOperation.Preview);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Edit_MakerOutsideGroup_IsDenied()
    {
        // The group owns the survey: its maker has no access of their own once it is made for a group.
        var result = await EvaluateAsync(
            CreateUser(AuthorId), Detail(SurveyStatus.Draft, AuthorId, Guid.NewGuid()), SurveyOperation.Edit);

        result.Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(SurveyStatus.Closed, true, true)]
    [Xunit.InlineData(SurveyStatus.Open, true, false)]
    [Xunit.InlineData(SurveyStatus.Closed, false, false)]
    public async Task ViewSharedResults_SharedClosedSurvey_IsAllowed(SurveyStatus status, bool shared, bool expected)
    {
        var detail = new SurveyDetail(Guid.NewGuid(), status, EmptyEditable() with { ShareResults = shared }, AuthorId);

        var result = await EvaluateAsync(CreateUser(OtherUserId), detail, SurveyOperation.ViewSharedResults);

        result.Should().Be(expected);
    }

    private void HoldOnGroup(Guid userId, string key, Guid groupId) =>
        _holdings.Add((userId, key, new Owner(SurveysPermissions.WorkgroupKind, groupId)));

    [HumansFact]
    public async Task Operations_Unauthenticated_AreDenied()
    {
        var unauthenticated = new ClaimsPrincipal(new ClaimsIdentity());
        var result = await EvaluateAsync(unauthenticated, Detail(SurveyStatus.Draft, AuthorId), SurveyOperation.Edit);
        result.Should().BeFalse();
    }

    private async Task<bool> EvaluateAsync(ClaimsPrincipal user, SurveyDetail resource, SurveyOperation op)
    {
        var requirement = new SurveyOperationRequirement(op);
        var context = new AuthorizationHandlerContext([requirement], user, resource);
        SignIn(user);
        await _handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    /// <summary>The caller and their held roles come from the test's principal.</summary>
    private void SignIn(ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            _caller.AsNobody();
            return;
        }
        _caller.AsUser(userId);
        _heldRoles[userId] = user.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
    }

    private static SurveyDetail Detail(SurveyStatus status, Guid createdByUserId, Guid? madeFor = null) =>
        new(Guid.NewGuid(), status, EmptyEditable() with { MadeForId = madeFor }, createdByUserId);

    private static SurveyEditInput EmptyEditable() =>
        new(
            LocalizedText.Empty, LocalizedText.Empty, LocalizedText.Empty,
            LocalizedText.Empty, LocalizedText.Empty,
            "en", false, null, null, null, null, null, null, []);

    private static ClaimsPrincipal CreateUser(Guid userId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));

    private static ClaimsPrincipal CreateUserWithRole(string role) =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role)],
            "test"));
}
