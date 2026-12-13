using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Budget.Contracts;
using Humans.Budget.Data;
using Humans.Finance.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime.Testing;
using NSubstitute;
using Xunit;
using BudgetServiceImpl = Humans.Budget.Services.BudgetService;

namespace Humans.Budget.Tests.Services;

/// <summary>Who may open a budget category and edit its line items, as the service reads its caller.</summary>
public sealed class BudgetAccessTests
{
    private static readonly Guid EditorTeamId = Guid.NewGuid();
    private static readonly Guid OtherTeamId = Guid.NewGuid();

    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly BudgetServiceImpl _service;

    public BudgetAccessTests()
    {
        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        _service = new BudgetServiceImpl(Substitute.For<IBudgetRepository>(), Substitute.For<IAuditLogService>(),
            Substitute.For<ITemporaryAuditImport>(), Substitute.For<ISettingsService>(), Substitute.For<ITeamService>(),
            _users, _caller, _roles, _permissions, new FakeClock(default), NullLogger<BudgetServiceImpl>.Instance);
    }

    public static TheoryData<string, string, bool, bool, bool, bool, bool> EditCases => new()
    {
        { "admin", "other", false, false, false, true, true },
        { "admin", "other", true, false, false, true, true },
        { "finance-admin", "other", false, false, true, true, true },
        { "finance-admin", "none", false, false, false, true, true },
        { "editor", "editor", false, false, false, true, true },
        { "editor", "other", false, false, false, true, false },
        { "editor", "editor", true, false, false, true, false },
        { "editor", "editor", false, true, false, true, false },
        { "editor", "editor", false, false, true, true, false },
        { "editor", "none", false, false, false, true, false },
        { "editor", "editor", false, false, false, false, true },
        { "regular", "editor", false, false, false, true, false },
        { "nobody", "editor", false, false, false, true, false },
        { "system", "editor", false, false, false, true, false },
    };

    [HumansTheory]
    [MemberData(nameof(EditCases))]
    public async Task CanEditCategoryAsync_Caller_MatchesRule(
        string caller, string team, bool restricted, bool archived, bool ticketing, bool hasGroup, bool expected)
    {
        SetCaller(caller);

        var allowed = await _service.CanEditCategoryAsync(Category(team, restricted, archived, ticketing, hasGroup));

        allowed.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData("finance-admin", "none", true, true, true, true)]
    [InlineData("editor", "editor", false, false, false, true)]
    [InlineData("editor", "other", false, true, false, true)]
    [InlineData("editor", "none", false, false, false, true)]
    [InlineData("editor", "editor", true, false, false, false)]
    [InlineData("editor", "editor", false, false, true, false)]
    [InlineData("regular", "editor", false, false, false, false)]
    [InlineData("nobody", "editor", false, false, false, false)]
    public async Task CanViewCategoryAsync_Caller_MatchesRule(
        string caller, string team, bool restricted, bool archived, bool ticketing, bool expected)
    {
        SetCaller(caller);

        var allowed = await _service.CanViewCategoryAsync(Category(team, restricted, archived, ticketing));

        allowed.Should().Be(expected);
    }

    [HumansFact]
    public async Task CanEditCategoryAsync_MergedAwayFinanceAdmin_UsesSurvivor()
    {
        var cookieId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        _users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = survivorId }, [], [], null));
        _roles.HasActiveRoleAsync(survivorId, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>()).Returns(true);
        _caller.AsUser(cookieId);

        (await _service.CanEditCategoryAsync(Category("other"))).Should().BeTrue();
    }

    [HumansTheory]
    [InlineData("nobody")]
    [InlineData("system")]
    [InlineData("editor")]
    public async Task CreateYearAsync_NotFinanceAdmin_Throws(string caller)
    {
        SetCaller(caller);

        var act = () => _service.CreateYearAsync("2027", "Budget 2027");

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task DeleteLineItemAsync_OtherDepartment_Throws()
    {
        SetCaller("editor");
        var lineItemId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var repository = Substitute.For<IBudgetRepository>();
        repository.GetLineItemCategoryIdAsync(lineItemId, Arg.Any<CancellationToken>()).Returns(categoryId);
        repository.GetCategoryByIdAsync(categoryId, Arg.Any<CancellationToken>())
            .Returns(new Humans.Budget.Domain.BudgetCategory { Id = categoryId, TeamId = OtherTeamId, Name = "Other" });
        var service = new BudgetServiceImpl(repository, Substitute.For<IAuditLogService>(),
            Substitute.For<ITemporaryAuditImport>(), Substitute.For<ISettingsService>(), Substitute.For<ITeamService>(),
            _users, _caller, _roles, _permissions, new FakeClock(default), NullLogger<BudgetServiceImpl>.Instance);

        var act = () => service.DeleteLineItemAsync(lineItemId);

        await act.Should().ThrowAsync<AccessDeniedException>();
        await repository.DidNotReceiveWithAnyArgs().DeleteLineItemAsync(default, default!, default);
    }

    private void SetCaller(string kind)
    {
        var userId = Guid.NewGuid();
        switch (kind)
        {
            case "nobody": _caller.AsNobody(); return;
            case "system": _caller.AsSystem("TestJob"); return;
            case "admin": _roles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(true); break;
            case "finance-admin":
                _roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>()).Returns(true);
                break;
            case "editor":
                _permissions.HasAsync(BudgetPermissions.Edit, new Owner(TeamOwner.Kind, EditorTeamId), Arg.Any<CancellationToken>())
                    .Returns(true);
                _permissions.GetOwnersAsync(BudgetPermissions.Edit, Arg.Any<CancellationToken>())
                    .Returns([new Owner(TeamOwner.Kind, EditorTeamId)]);
                break;
        }
        _caller.AsUser(userId);
    }

    private static BudgetCategorySnapshot Category(
        string team, bool restricted = false, bool archived = false, bool ticketing = false, bool hasGroup = true)
    {
        Guid? teamId = team switch
        {
            "editor" => EditorTeamId,
            "other" => OtherTeamId,
            _ => null,
        };
        var yearId = Guid.NewGuid();
        return new BudgetCategorySnapshot(Guid.NewGuid(), Guid.NewGuid(), "Category", 0m, default, teamId, 0,
            hasGroup
                ? new BudgetCategoryGroupSnapshot(yearId, "Group", restricted, ticketing,
                    new BudgetCategoryYearSnapshot(yearId, "Budget 2026", archived))
                : null,
            []);
    }
}
