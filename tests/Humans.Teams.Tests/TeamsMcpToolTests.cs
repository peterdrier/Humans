using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Roles.Contracts;
using Humans.Teams.Authorization;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Teams.Mcp;
using Humans.Teams.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Teams.Tests;

public sealed class TeamsMcpToolTests
{
    private readonly Guid _actor = Guid.NewGuid();
    private readonly ITeamManagementService _teams = Substitute.For<ITeamManagementService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();

    private static TeamInfo Team(string slug, Guid? parent = null) => new(
        Guid.NewGuid(), slug, "Description", slug, true, false, SystemTeamType.None, true, false, false, false,
        Instant.FromUtc(2026, 1, 1, 0, 0), [], ParentTeamId: parent);

    private RequestContext<CallToolRequestParams> Context(params string[] roles) => new(
        Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" })
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _actor.ToString()),
            .. roles.Select(role => new Claim(ClaimTypes.Role, role))], "test")),
    };

    private void Seed(params TeamInfo[] teams)
    {
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams.ToDictionary(t => t.Id));
        foreach (var team in teams)
        {
            _teams.GetTeamAsync(team.Id, Arg.Any<CancellationToken>()).Returns(team);
            _teams.GetTeamBySlugAsync(team.Slug, Arg.Any<CancellationToken>()).Returns(team);
        }
        _users.GetUserInfoAsync(_actor, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(_actor));
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(call.Arg<IEnumerable<Guid>>().Distinct()
                .ToDictionary(id => id, id => UserFixtures.MakeUserInfo(id, UserFixtures.Profile(emergencyContactName: "Private emergency"), "Burner"))));
    }

    private void Manages(params TeamInfo[] teams)
    {
        _permissions.GetOwnersAsync(_actor, TeamsPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns(teams.Select(t => TeamOwner.Of(t.Id)).ToList());
        foreach (var team in teams)
            _permissions.HasAsync(_actor, TeamsPermissions.Manage, TeamOwner.Of(team.Id), Arg.Any<CancellationToken>()).Returns(true);
    }

    private IAuthorizationService Authorization() => new ServiceCollection().AddLogging()
        .AddAuthorizationCore(options => ((ISectionPolicies)new Section()).AddPolicies(options))
        .AddSingleton<IAuthorizationHandler>(new TeamsManagerHandler(_permissions))
        .BuildServiceProvider().GetRequiredService<IAuthorizationService>();

    private TeamsTool Reads() => new(_teams, new TeamPageService(_teams, Substitute.For<ITeamResourceService>(),
        _roles, _permissions, Substitute.For<IRoleService>()), _permissions, _users);

    private TeamManagerTool Writes() => new(_teams, _permissions, Authorization(), _audit);

    [HumansFact]
    public async Task Read_HiddenTeam_IsUnavailable()
    {
        var hidden = Team("hidden") with { IsHidden = true };
        Seed(hidden);
        await Assert.ThrowsAsync<McpException>(() => Reads().ReadAsync(Context(), hidden.Id.ToString()));
        var rows = (IReadOnlyList<TeamRow>)await Reads().ReadAsync(Context());
        rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Read_HiddenParent_RedactsParent()
    {
        var parent = Team("parent") with { IsHidden = true };
        var child = Team("child", parent.Id);
        Seed(parent, child);
        var result = (TeamView)await Reads().ReadAsync(Context(), child.Slug);
        result.Parent.Should().BeNull();
        result.Name.Should().Be(child.Name);
    }

    [HumansFact]
    public async Task Read_MissingProfile_UsesPublicDirectory()
    {
        var publicTeam = Team("public") with { IsPublicPage = true };
        var privateTeam = Team("private");
        Seed(publicTeam, privateTeam);
        _users.GetUserInfoAsync(_actor, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);
        var rows = (IReadOnlyList<TeamRow>)await Reads().ReadAsync(Context());
        rows.Should().ContainSingle().Which.Id.Should().Be(publicTeam.Id);
        await Assert.ThrowsAsync<McpException>(() => Reads().ReadAsync(Context(), privateTeam.Slug));
    }
    [HumansFact]
    public async Task Read_Board_SeesHiddenTeam()
    {
        var hidden = Team("hidden") with { IsHidden = true };
        Seed(hidden);
        _roles.IsUserBoardMemberAsync(_actor, Arg.Any<CancellationToken>()).Returns(true);
        var result = (TeamView)await Reads().ReadAsync(Context(RoleNames.Board), hidden.Slug);
        result.Id.Should().Be(hidden.Id);
        result.Manage.Should().BeFalse();
    }

    [HumansFact]
    public async Task Read_ManagedFilter_IncludesUnpromotedChildren()
    {
        var department = Team("department");
        var child = Team("child", department.Id);
        var sibling = Team("sibling", department.Id);
        Seed(department, child, sibling);
        Manages(child);
        var rows = (IReadOnlyList<TeamRow>)await Reads().ReadAsync(Context(), managed: true);
        rows.Should().ContainSingle().Which.Id.Should().Be(child.Id);
        rows[0].Parent.Should().Be(department.Slug);
    }

    [HumansFact]
    public async Task Read_Detail_ExportsBurnerNameOnly()
    {
        var memberId = Guid.NewGuid();
        var team = Team("team") with
        {
            Members = [new(Guid.NewGuid(), memberId, "Private legal name", "private@example.test", TeamMemberRole.Member, Instant.MinValue)],
        };
        Seed(team);
        var result = (TeamView)await Reads().ReadAsync(Context(), team.Slug);
        result.Members.Single().Name.Should().Be("Burner");
        var json = JsonSerializer.Serialize(result);
        json.Should().NotContain("Private legal name").And.NotContain("private@example.test").And.NotContain("Private emergency");
    }

    [HumansFact]
    public async Task Manage_SiblingTeam_IsDenied()
    {
        var own = Team("own");
        var sibling = Team("sibling");
        Seed(own, sibling);
        Manages(own);
        await Assert.ThrowsAsync<McpException>(() => Writes().ManageAsync(Context(), TeamManageAction.Page, sibling.Slug, content: "Changed"));
        await _teams.DidNotReceiveWithAnyArgs().UpdateTeamPageContentAsync(default, default, default!, default, default, default);
    }

    [HumansFact]
    public async Task Manage_ContentOnly_PreservesPageSettings()
    {
        var team = Team("team") with { IsPublicPage = true, CallsToAction = [new() { Text = "Join", Url = "/Teams/team/Join", Style = CallToActionStyle.Primary }] };
        Seed(team);
        Manages(team);
        _teams.UpdateTeamPageContentAsync(default, default, default!, default, default, default).ReturnsForAnyArgs(TeamPageUpdateResult.Success());
        await Writes().ManageAsync(Context(), TeamManageAction.Page, team.Slug, content: "New Markdown");
        await _teams.Received().UpdateTeamPageContentAsync(team.Id, "New Markdown",
            Arg.Is<IReadOnlyList<TeamPageCallToActionInput>>(links => links.Count == 1 && links[0].Text == "Join"),
            true, true, _actor, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Manage_EmptyLinks_PreservesContent()
    {
        var team = Team("team") with { PageContent = "Existing content", CallsToAction = [new() { Text = "Join", Url = "/join" }] };
        Seed(team);
        Manages(team);
        _teams.UpdateTeamPageContentAsync(default, default, default!, default, default, default).ReturnsForAnyArgs(TeamPageUpdateResult.Success());
        await Writes().ManageAsync(Context(), TeamManageAction.Page, team.Slug, links: []);
        await _teams.Received().UpdateTeamPageContentAsync(team.Id, "Existing content",
            Arg.Is<IReadOnlyList<TeamPageCallToActionInput>>(links => links.Count == 0), false, true, _actor, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Manage_ServiceRefusal_IsReported()
    {
        var team = Team("team");
        Seed(team);
        Manages(team);
        _teams.UpdateTeamPageContentAsync(default, default, default!, default, default, default)
            .ReturnsForAnyArgs(TeamPageUpdateResult.Failed("Unsafe URL"));
        var error = await Assert.ThrowsAsync<McpException>(() => Writes().ManageAsync(Context(), TeamManageAction.Page, team.Slug,
            links: [new("Unsafe", "javascript:alert(1)")]));
        error.Message.Should().Be("Unsafe URL");
    }

    [HumansFact]
    public async Task Manage_OversizedContent_IsRejected()
    {
        var team = Team("team");
        Seed(team);
        Manages(team);
        await Assert.ThrowsAsync<McpException>(() => Writes().ManageAsync(Context(), TeamManageAction.Page, team.Slug, content: new string('x', 50001)));
        await _teams.DidNotReceiveWithAnyArgs().UpdateTeamPageContentAsync(default, default, default!, default, default, default);
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Manage_Coordinator_CannotEditSettings(int value)
    {
        var team = Team("team");
        Seed(team);
        Manages(team);
        var action = (TeamManageAction)value;
        await Assert.ThrowsAsync<McpException>(() => Writes().ManageAsync(Context(), action, action == TeamManageAction.Edit ? team.Slug : null, name: "Changed"));
    }

    [HumansFact]
    public async Task Manage_Add_ReturnsIdentityWithAudit()
    {
        var parent = Team("department");
        Seed(parent);
        var created = new Team { Id = Guid.NewGuid(), Name = "Project", Slug = "project", ParentTeamId = parent.Id };
        _teams.CreateTeamWithGoogleGroupAsync("Project", "Plan", true, parent.Id, null, false, Arg.Any<CancellationToken>())
            .Returns(new TeamUpdateResult(Team: created));
        var result = await Writes().ManageAsync(Context(TeamsRoles.TeamsAdmin), TeamManageAction.Add, name: "Project", description: "Plan", parent: parent.Slug);
        result.Id.Should().Be(created.Id);
        result.Slug.Should().Be("project");
        await _audit.Received().LogAsync(TeamsAuditActions.TeamCreated, nameof(Team), created.Id, Arg.Any<string>(), _actor, null, null);
    }

    [HumansFact]
    public async Task Manage_AddRefused_ReportsFailure()
    {
        _teams.CreateTeamWithGoogleGroupAsync(default!, default, default).ReturnsForAnyArgs(new TeamUpdateResult(ErrorMessage: "Invalid parent"));
        var error = await Assert.ThrowsAsync<McpException>(() => Writes().ManageAsync(Context(TeamsRoles.TeamsAdmin), TeamManageAction.Add, name: "Project"));
        error.Message.Should().Be("Invalid parent");
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, Guid.Empty);
    }
    [HumansFact]
    public async Task Manage_EditDescription_PreservesSettings()
    {
        var team = Team("team", Guid.NewGuid()) with { CustomSlug = "custom", GoogleGroupPrefix = "group", IsHidden = true, IsSensitive = true };
        Seed(team);
        _teams.UpdateTeamAsync(default, default!, default, default, default).ReturnsForAnyArgs(new TeamUpdateResult(Team: new Team { Id = team.Id, Name = team.Name, Slug = team.Slug }));
        await Writes().ManageAsync(Context(TeamsRoles.TeamsAdmin), TeamManageAction.Edit, team.Slug, description: "Updated");
        await _teams.Received().UpdateTeamAsync(team.Id, team.Name, "Updated", team.RequiresApproval, team.IsActive,
            team.ParentTeamId, team.GoogleGroupPrefix, team.CustomSlug, null, null, null, null, null, Arg.Any<CancellationToken>());
        await _audit.Received().LogAsync(TeamsAuditActions.TeamUpdated, nameof(Team), team.Id, Arg.Any<string>(), _actor, null, null);
    }

    [HumansTheory]
    [InlineData(RoleNames.Board, false)]
    [InlineData(TeamsRoles.TeamsAdmin, true)]
    [InlineData(RoleNames.Admin, true)]
    public async Task Authorize_SystemRole_MatchesManagerAudience(string role, bool expected)
    {
        var result = await Authorization().AuthorizeAsync(Context(role).User!, TeamsManagerPolicy.Name);
        result.Succeeded.Should().Be(expected);
    }

    [HumansFact]
    public async Task Authorize_ScopedManager_IsAdmitted()
    {
        Manages(Team("team"));
        (await Authorization().AuthorizeAsync(Context().User!, TeamsManagerPolicy.Name)).Succeeded.Should().BeTrue();
    }
}