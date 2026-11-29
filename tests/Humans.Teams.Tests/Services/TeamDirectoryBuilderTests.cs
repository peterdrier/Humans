using Humans.Base.Constants;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Enums;
using Humans.Google.Contracts;
using Humans.Teams.Contracts;
using Humans.Teams.Services;
using NodaTime;
using NSubstitute;

namespace Humans.Teams.Tests.Services;

/// <summary>
/// The directory's visibility rules: hidden teams reach only Admin/TeamsAdmin/Board, sub-teams
/// appear only when promoted, anonymous visitors see public departments alone.
/// </summary>
public sealed class TeamDirectoryBuilderTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 9, 5, 12, 0);
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();

    private static TeamInfo Team(
        string name,
        Guid? parentId = null,
        bool isHidden = false,
        bool isPublicPage = false,
        bool isPromoted = false,
        bool isActive = true,
        SystemTeamType systemType = SystemTeamType.None,
        params Guid[] memberIds) =>
        new(
            Guid.NewGuid(), name, null, name.ToLowerInvariant(),
            IsActive: isActive,
            IsSystemTeam: systemType != SystemTeamType.None,
            SystemTeamType: systemType,
            RequiresApproval: false,
            IsPublicPage: isPublicPage,
            IsHidden: isHidden,
            IsPromotedToDirectory: isPromoted,
            CreatedAt: Now,
            Members: memberIds
                .Select(id => new TeamMemberInfo(Guid.NewGuid(), id, "m", null, TeamMemberRole.Member, Now))
                .ToList(),
            ParentTeamId: parentId);

    private static IReadOnlyDictionary<Guid, TeamInfo> Graph(params TeamInfo[] teams) =>
        teams.ToDictionary(t => t.Id);

    private async Task<TeamDirectoryResult> GetDirectoryAsync(
        IReadOnlyDictionary<Guid, TeamInfo> graph, Guid? userId, CancellationToken ct)
    {
        var teams = Substitute.For<ITeamManagementService>();
        teams.GetTeamsAsync(ct).Returns(graph);
        var pages = new TeamPageService(teams, Substitute.For<ITeamResourceService>(), _roles,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), Infrastructure.TestRoles.With());
        return await pages.GetTeamDirectoryAsync(userId, ct);
    }

    [HumansTheory]
    [Xunit.InlineData("anonymous")]
    [Xunit.InlineData("member")]
    [Xunit.InlineData(RoleNames.Admin)]
    [Xunit.InlineData(RoleNames.Board)]
    [Xunit.InlineData(TeamsRoles.TeamsAdmin)]
    public async Task HiddenParentMetadata_RequiresPrivilegedRole(string role)
    {
        var viewer = Guid.NewGuid();
        _roles.IsUserAdminAsync(viewer, Arg.Any<CancellationToken>()).Returns(string.Equals(role, RoleNames.Admin, StringComparison.Ordinal));
        _roles.IsUserBoardMemberAsync(viewer, Arg.Any<CancellationToken>()).Returns(string.Equals(role, RoleNames.Board, StringComparison.Ordinal));
        _roles.IsUserTeamsAdminAsync(viewer, Arg.Any<CancellationToken>()).Returns(string.Equals(role, TeamsRoles.TeamsAdmin, StringComparison.Ordinal));
        var parent = Team("Private", isHidden: true);
        var child = Team("Visible", parentId: parent.Id, isPromoted: true);

        var result = await GetDirectoryAsync(Graph(parent, child),
            string.Equals(role, "anonymous", StringComparison.Ordinal) ? null : viewer, Xunit.TestContext.Current.CancellationToken);

        var row = result.Departments.Should().ContainSingle().Subject;
        var privileged = role is RoleNames.Admin or RoleNames.Board or TeamsRoles.TeamsAdmin;
        row.ParentTeamName.Should().Be(privileged ? parent.Name : null);
        row.ParentTeamSlug.Should().Be(privileged ? parent.Slug : null);
    }

    [HumansFact]
    public async Task Anonymous_SeesPublicDepartmentsAndPromotedSubTeamsOnly()
    {
        var publicDept = Team("Build", isPublicPage: true);
        var privateDept = Team("Cantina");
        var hiddenPublic = Team("Secret", isHidden: true, isPublicPage: true);
        var inactivePublic = Team("Old", isPublicPage: true, isActive: false);
        var promotedChild = Team("Logo", parentId: publicDept.Id, isPromoted: true);
        var plainChild = Team("Signs", parentId: publicDept.Id);
        var system = Team("Volunteers", isPublicPage: true, systemType: SystemTeamType.Volunteers);

        var result = await GetDirectoryAsync(
            Graph(publicDept, privateDept, hiddenPublic, inactivePublic, promotedChild, plainChild, system),
            userId: null, Xunit.TestContext.Current.CancellationToken);

        result.IsAuthenticated.Should().BeFalse();
        result.Departments.Select(t => t.Name).Should().BeEquivalentTo("Build", "Logo");
        result.MyTeams.Should().BeEmpty();
        result.SystemTeams.Should().BeEmpty();
        result.HiddenTeams.Should().BeEmpty();
        result.Departments.Single(t => string.Equals(t.Name, "Logo", StringComparison.Ordinal)).ParentTeamName.Should().Be("Build");
    }

    [HumansFact]
    public async Task Member_NeverSeesHiddenTeams_EvenTheirOwn()
    {
        var user = Guid.NewGuid();
        var dept = Team("Build", memberIds: user);
        var hidden = Team("Secret", isHidden: true, memberIds: user);
        var otherDept = Team("Cantina");
        var plainChild = Team("Signs", parentId: dept.Id);
        var system = Team("Volunteers", systemType: SystemTeamType.Volunteers);

        var result = await GetDirectoryAsync(
            Graph(dept, hidden, otherDept, plainChild, system),
            user, Xunit.TestContext.Current.CancellationToken);

        result.CanCreateTeam.Should().BeFalse();
        result.MyTeams.Select(t => t.Name).Should().BeEquivalentTo("Build");
        result.Departments.Select(t => t.Name).Should().BeEquivalentTo("Cantina");
        result.SystemTeams.Select(t => t.Name).Should().BeEquivalentTo("Volunteers");
        result.HiddenTeams.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Admin_SeesHiddenTeamsAndMayCreate()
    {
        var admin = Guid.NewGuid();
        _roles.IsUserAdminAsync(admin, Arg.Any<CancellationToken>()).Returns(true);
        var dept = Team("Build");
        var hidden = Team("Secret", isHidden: true);

        var result = await GetDirectoryAsync(
            Graph(dept, hidden), admin, Xunit.TestContext.Current.CancellationToken);

        result.CanCreateTeam.Should().BeTrue();
        result.Departments.Select(t => t.Name).Should().BeEquivalentTo("Build");
        result.HiddenTeams.Select(t => t.Name).Should().BeEquivalentTo("Secret");
    }

    [HumansFact]
    public async Task Board_SeesHiddenTeamsButMayNotCreate()
    {
        var board = Guid.NewGuid();
        _roles.IsUserBoardMemberAsync(board, Arg.Any<CancellationToken>()).Returns(true);
        var hidden = Team("Secret", isHidden: true);

        var result = await GetDirectoryAsync(
            Graph(hidden), board, Xunit.TestContext.Current.CancellationToken);

        result.CanCreateTeam.Should().BeFalse();
        result.HiddenTeams.Select(t => t.Name).Should().BeEquivalentTo("Secret");
    }

    [HumansFact]
    public void Tree_NestsSubTeamsUnderDepartments_AndDropsHiddenSystemInactive()
    {
        var member = Guid.NewGuid();
        var build = Team("Build", isPublicPage: true, memberIds: [member, Guid.NewGuid()]);
        var art = Team("Art");
        var hidden = Team("Secret", isHidden: true);
        var inactive = Team("Old", isActive: false);
        var system = Team("Volunteers", systemType: SystemTeamType.Volunteers);
        var logo = Team("Logo", parentId: build.Id, isPromoted: true, memberIds: member);
        var signs = Team("Signs", parentId: build.Id);
        var hiddenChild = Team("Vault", parentId: build.Id, isHidden: true);
        var orphanOfHidden = Team("Keys", parentId: hidden.Id);
        var grandchild = Team("Fonts", parentId: logo.Id);

        var tree = TeamDirectoryBuilder.BuildTree(
            Graph(build, art, hidden, inactive, system, logo, signs, hiddenChild, orphanOfHidden, grandchild),
            isAuthenticated: true);

        tree.Select(n => n.Name).Should().Equal("Art", "Build");
        tree.Should().AllSatisfy(n => n.IsLinkable.Should().BeTrue());
        var buildNode = tree[1];
        buildNode.MemberCount.Should().Be(2);
        buildNode.Children.Select(c => c.Name).Should().Equal("Logo", "Signs");
        buildNode.Children[1].IsLinkable.Should().BeTrue();
        buildNode.Children[0].Children.Select(c => c.Name).Should().Equal("Fonts");
    }

    [HumansFact]
    public void Tree_Anonymous_SeesPublicDepartmentsOnly_AndLinksPromotedSubTeams()
    {
        var build = Team("Build", isPublicPage: true);
        var privateDept = Team("Cantina");
        var logo = Team("Logo", parentId: build.Id, isPromoted: true);
        var signs = Team("Signs", parentId: build.Id);
        var privateChild = Team("Bar", parentId: privateDept.Id, isPromoted: true);

        var tree = TeamDirectoryBuilder.BuildTree(
            Graph(build, privateDept, logo, signs, privateChild), isAuthenticated: false);

        tree.Select(n => n.Name).Should().Equal("Build");
        tree[0].IsLinkable.Should().BeTrue();
        tree[0].Children.Select(c => (c.Name, c.IsLinkable)).Should().Equal(("Logo", true), ("Signs", false));
    }
}
