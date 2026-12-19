using Humans.Base.Authorization;
using Microsoft.Extensions.Localization;
using Humans.Roles.Contracts;
using System.Globalization;
using System.Resources;
using Humans.Base.Interfaces;
using Xunit;
using Humans.Base.Helpers;
using Humans.Base.Extensions;
// User.DisplayName is Obsolete; the seeders still set it.
#pragma warning disable CS0618
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Services;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Email.Contracts;
using Humans.Notifications.Contracts;
using Humans.Google.Contracts;
using Humans.Google.Data;
using Humans.Google.Services;
using Humans.Teams.Contracts;
using Humans.Teams.Data;
using Humans.Teams.Domain;
using Humans.Teams.Services;
using Humans.Teams.Tests.Infrastructure;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;
using RolePeriod = Humans.Teams.Contracts.RolePeriod;
using SystemRoleService = Humans.Auth.Services.SystemRoleService;
using TeamService = Humans.Teams.Services.TeamService;

namespace Humans.Teams.Tests.Services;

public sealed class TeamServiceTests : TeamsTestHarness
{
    private readonly FakeCurrentUserContext _caller = new();
    public enum CanonicalNotice { JoinRequest, MemberJoined, Approved, Rejected, Added, Removed }

    [HumansTheory]
    [InlineData(CanonicalNotice.Approved)]
    [InlineData(CanonicalNotice.Rejected)]
    [InlineData(CanonicalNotice.Added)]
    [InlineData(CanonicalNotice.Removed)]
    public async Task CanonicalNoticeRecipients_TeamMembership(CanonicalNotice notice)
    {
        var source = Guid.NewGuid();
        var live = Guid.NewGuid();
        var other = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        var liveInfo = UserInfo.Create(new User { Id = live, BurnerName = "Live", PreferredLanguage = "es" },
            [new UserEmail { UserId = live, Email = "live@example.org", IsVerified = true, IsPrimary = true }], [], null);
        foreach (var id in new[] { source, live, other })
            users.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(id == other
                ? UserInfo.Create(new User { Id = other, PreferredLanguage = "es" }, [], [], null) : liveInfo);
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [source] = liveInfo });
        var team = new Team { Id = Guid.NewGuid(), Name = "Team", Slug = "team" };
        foreach (var id in new[] { source, live, other })
            team.Members.Add(new TeamMember { Id = Guid.NewGuid(), TeamId = team.Id, UserId = id, Role = TeamMemberRole.Coordinator });
        var provider = new ServiceLocatorBuilder().With(users).With<ITeamResourceService>(_teamResourceService)
            .With(_emailService).With(TestTeamsEmails.Create()).Build();
        var notices = new TeamService(Substitute.For<ITeamRepository>(), Substitute.For<IAuditLogService>(), Notifier,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), Substitute.For<Humans.Auth.Contracts.ISystemRoleService>(), new FakeCurrentUserContext(), provider, Clock, NullLogger<TeamService>.Instance);
        switch (notice)
        {
            case CanonicalNotice.JoinRequest: await notices.SendTeamJoinRequestSubmittedNotificationAsync(team, source, CancellationToken.None); break;
            case CanonicalNotice.Approved: await notices.SendJoinRequestApprovedNotificationAsync(team, source, CancellationToken.None); break;
            case CanonicalNotice.Rejected: await notices.SendJoinRequestRejectedNotificationAsync(team, source, CancellationToken.None); break;
            case CanonicalNotice.Added: await notices.SendAddedToTeamEmailAsync(source, team, CancellationToken.None); break;
            case CanonicalNotice.Removed: await notices.SendMemberRemovedNotificationAsync(team, source, team.Id, CancellationToken.None); break;
        }

        var recipients = Notifier.ReceivedCalls().SelectMany(call => (IReadOnlyList<Guid>)call.GetArguments()[4]!).ToList();
        recipients.Should().BeEquivalentTo(notice is CanonicalNotice.JoinRequest or CanonicalNotice.MemberJoined
            ? new[] { live, other } : [live]);
    }

    [HumansFact]
    public async Task SendAddedToTeamEmail_Tombstone_SkipsWelcome()
    {
        var id = Guid.NewGuid();
        var user = UserInfo.Create(new User { Id = id, Email = "member@example.org", State = UserState.Deleted },
            [new UserEmail { UserId = id, Email = "member@example.org", IsVerified = true, IsPrimary = true }], [], null);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [id] = user });
        var provider = new ServiceLocatorBuilder().With(users).With<ITeamResourceService>(_teamResourceService)
            .With(_emailService).With(TestTeamsEmails.Create()).Build();
        var service = new TeamService(Substitute.For<ITeamRepository>(), AuditLog, Notifier,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), Substitute.For<Humans.Auth.Contracts.ISystemRoleService>(), new FakeCurrentUserContext(), provider, Clock, NullLogger<TeamService>.Instance);
        var team = new Team { Id = Guid.NewGuid(), Name = "Team", Slug = "team" };

        await service.SendAddedToTeamEmailAsync(id, team, CancellationToken.None);

        _emailService.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
        await _teamResourceService.DidNotReceiveWithAnyArgs().GetTeamResourcesAsync(default);
    }

    private readonly TeamService _service;
    private readonly ITeamManagementService _teamCache = Substitute.For<ITeamManagementService>();
    private readonly TeamPageService _pages;
    private readonly IUserService _userService;
    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    private readonly ITeamResourceManagement _teamResourceService;
    private readonly IGoogleSyncWrite _googleSyncService = Substitute.For<IGoogleSyncWrite>();
    private readonly IGoogleGroupSync _groupSync = Substitute.For<IGoogleGroupSync>();
    private readonly ISystemTeamSync _systemTeamSync = Substitute.For<ISystemTeamSync>();
    private readonly IRoleWrite _roleWrite = Substitute.For<IRoleWrite>();
    private readonly IRoleService _roles = TestRoles.With();

    private Guid SeedAdminId()
    {
        var id = Guid.NewGuid();
        SeedSystemRole(id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        return id;
    }

    public TeamServiceTests()
    {
        var systemRoleService = new SystemRoleService(
            new SystemRoleRepository(AuthDbFactory),
            Substitute.For<IUserService>(),
            AuditLog,
            Notifier,
            new CachingSystemRoleService(
                Substitute.For<IServiceScopeFactory>(), Clock,
                NullLogger<CachingSystemRoleService>.Instance),
            new RoleCatalog(new RoleDefinition[]
            {
                new(RoleNames.Admin, "Admin", "", ""),
                new(RoleNames.Board, "Board", "", ""),
                new(TeamsRoles.TeamsAdmin, "Teams Admin", "", ""),
            }),
            Clock,
            NullLogger<SystemRoleService>.Instance,
            Substitute.For<Humans.Base.Authorization.ICurrentUserContext>(),
            []);
        _teamResourceService = Substitute.For<ITeamResourceManagement>();
        _teamResourceService
            .GetTeamResourceSummariesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamResourceSummary>());

        // Capture the user service to a local before threading it into the locator builder:
        // NSubstitute can't attach an outer .Returns() to a factory that itself configures substitute calls.
        var userService = _userService = NewDbBackedUserService();
        var googleOutboxService = new GoogleSyncOutboxService(
            new GoogleSyncOutboxRepository(GoogleDbFactory));
        var permissions = TestTeamPermissions.Create(systemRoleService, () => _service!, _caller);
        var serviceProvider = new ServiceLocatorBuilder()
            .With<ITeamManagement>()
            .With(_teamCache)
            .With<ISystemRoleService>(systemRoleService)
            .With(_emailService)
            .With(TestTeamsEmails.Create())
            .With(_systemTeamSync)
            .With(_roleWrite)
            .With(_roles)
            .With(_googleSyncService)
            .With(_groupSync)
            .With<IGoogleSyncOutboxService>(googleOutboxService)
            .With<ITeamResourceService>(_teamResourceService)
            .With(userService)
            .With(userService)
            .Build();

        _service = new TeamService(
            new TeamRepository(TeamsDbFactory),
            AuditLog,
            Notifier,
            permissions,
            systemRoleService,
            _caller,
            serviceProvider,
            Clock,
            NullLogger<TeamService>.Instance);
        _pages = new TeamPageService(
            _service, _teamResourceService, systemRoleService, permissions, TestViewers.WithProfiles(), _caller, _roles);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_IncludesArchivedMembershipHistory(bool requestArchivedId)
    {
        var survivor = SeedUser();
        var archived = SeedUser();
        var unrelated = SeedUser();
        var currentTeam = SeedTeam("Current team");
        var previousTeam = SeedTeam("Previous team");
        var unrelatedTeam = SeedTeam("Unrelated team");
        SeedTeamMember(currentTeam.Id, survivor.Id);
        var previous = SeedTeamMember(previousTeam.Id, archived.Id, leftAt: Clock.GetCurrentInstant());
        SeedTeamMember(unrelatedTeam.Id, unrelated.Id);
        await SaveAllAsync();
        TeamsDb.ChangeTracker.Clear();
        var info = (await _userService.GetUserInfoAsync(survivor.Id))!
            with
        { MergedUserIds = [archived.Id], };
        _userService.GetUserInfoAsync(survivor.Id, Arg.Any<CancellationToken>()).Returns(info);
        _userService.GetUserInfoAsync(archived.Id, Arg.Any<CancellationToken>()).Returns(info);

        var slices = await _service.ContributeForUserAsync(
            requestArchivedId ? archived.Id : survivor.Id, CancellationToken.None);

        var rows = System.Text.Json.JsonSerializer.SerializeToElement(slices.Single(s =>
                string.Equals(s.SectionName, TeamService.TeamMemberships, StringComparison.Ordinal)).Data)
            .EnumerateArray().ToArray();
        rows.Select(r => r.GetProperty("TeamName").GetString())
            .Should().BeEquivalentTo(["Current team", "Previous team"]);
        rows.Single(r => string.Equals(r.GetProperty("TeamName").GetString(), "Previous team", StringComparison.Ordinal))
            .GetProperty("LeftAt").GetString().Should().Be(previous.LeftAt.ToIso8601());
    }

    [HumansFact]
    public async Task ContributeForUserAsync_IncludesJoinRequestReviewAndOrderedStateHistory()
    {
        var team = SeedTeam("Export team");
        var user = SeedUser();
        var now = Clock.GetCurrentInstant();
        var request = new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = user.Id,
            Status = TeamJoinRequestStatus.Rejected,
            RequestedAt = now - Duration.FromHours(1),
            ResolvedAt = now,
            Message = "Please let me join",
            ReviewNotes = "No vacancies",
        };
        request.StateHistory.Add(new TeamJoinRequestStateHistory
        {
            Id = Guid.NewGuid(),
            TeamJoinRequestId = request.Id,
            Status = TeamJoinRequestStatus.Rejected,
            ChangedAt = now,
            ChangedByUserId = Guid.NewGuid(),
            Notes = "No vacancies",
        });
        request.StateHistory.Add(new TeamJoinRequestStateHistory
        {
            Id = Guid.NewGuid(),
            TeamJoinRequestId = request.Id,
            Status = TeamJoinRequestStatus.Pending,
            ChangedAt = request.RequestedAt,
            ChangedByUserId = user.Id,
            Notes = "Requested membership",
        });
        TeamsDb.TeamJoinRequests.Add(request);
        TeamsDb.TeamJoinRequests.Add(new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = Guid.NewGuid(),
            RequestedAt = now,
            Message = "Someone else's request",
        });
        await SaveAllAsync();
        TeamsDb.ChangeTracker.Clear();

        var slices = await _service.ContributeForUserAsync(user.Id, CancellationToken.None);
        var slice = slices.Single(x => string.Equals(x.SectionName, "TeamJoinRequests", StringComparison.Ordinal));
        var exported = System.Text.Json.JsonSerializer.SerializeToElement(slice.Data).EnumerateArray().Single();
        exported.GetProperty("Message").GetString().Should().Be(request.Message);
        exported.GetProperty("ReviewNotes").GetString().Should().Be("No vacancies");
        var history = exported.GetProperty("StateHistory").EnumerateArray().ToList();
        history.Should().HaveCount(2);
        history.Select(x => x.GetProperty("Notes").GetString()).Should().Equal("Requested membership", "No vacancies");
        history[0].GetProperty("ChangedAt").GetString().Should().Be(request.RequestedAt.ToIso8601());
    }

    [HumansFact]
    public async Task CreateTeamAsync_ReservedSlug_Throws()
    {
        var act = () => _service.CreateTeamAsync("Roster", null, requiresApproval: false);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*reserved route*");
    }

    [HumansFact]
    public async Task CreateTeamAsync_ParentNotFound_Throws()
    {
        var act = () => _service.CreateTeamAsync(
            "Child", null, requiresApproval: false, parentTeamId: Guid.NewGuid());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [HumansFact]
    public async Task CreateTeamAsync_ParentIsSystemTeam_Throws()
    {
        var parent = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        await SaveAllAsync();

        var act = () => _service.CreateTeamAsync(
            "Child", null, requiresApproval: false, parentTeamId: parent.Id);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*System teams cannot be parents*");
    }

    [HumansFact]
    public async Task CreateTeamAsync_ParentAlreadyHasParent_Throws()
    {
        var grandparent = SeedTeam("Department");
        var parent = SeedTeam("SubTeam");
        parent.ParentTeamId = grandparent.Id;
        await SaveAllAsync();

        var act = () => _service.CreateTeamAsync(
            "GrandChild", null, requiresApproval: false, parentTeamId: parent.Id);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already has a parent*");
    }

    [HumansFact]
    public async Task CreateTeamAsync_PersistsAllFields()
    {
        var result = await _service.CreateTeamAsync(
            name: "Engineering",
            description: "Builds things",
            requiresApproval: true,
            parentTeamId: null,
            googleGroupPrefix: "eng",
            isHidden: true);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == result.Id);
        stored.Name.Should().Be("Engineering");
        stored.Description.Should().Be("Builds things");
        stored.Slug.Should().Be("engineering");
        stored.IsActive.Should().BeTrue();
        stored.RequiresApproval.Should().BeTrue();
        stored.IsHidden.Should().BeTrue();
        stored.GoogleGroupPrefix.Should().Be("eng");
        stored.ParentTeamId.Should().BeNull();
        stored.SystemTeamType.Should().Be(SystemTeamType.None);
        stored.CreatedAt.Should().Be(Clock.GetCurrentInstant());
        stored.UpdatedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task CreateTeamAsync_ValidParent_PersistsParentId()
    {
        var parent = SeedTeam("Department");
        await SaveAllAsync();

        var result = await _service.CreateTeamAsync(
            "SubTeam", null, requiresApproval: false, parentTeamId: parent.Id);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == result.Id);
        stored.ParentTeamId.Should().Be(parent.Id);
    }

    [HumansTheory]
    [InlineData("🔥🔥")]
    [InlineData("日本のチーム")]
    public async Task CreateTeamAsync_NonAsciiNamesGetDistinctUsableSlugs(string name)
    {
        var first = await _service.CreateTeamAsync(name, null, false);
        var second = await _service.CreateTeamAsync(name, null, false);

        foreach (var team in new[] { first, second })
        {
            SlugHelper.IsValidKebabSlug(team.Slug, maxLength: 256).Should().BeTrue();
            var read = await _service.GetTeamBySlugAsync(team.Slug);
            read!.Id.Should().Be(team.Id);
            read.Name.Should().Be(name);
        }
        first.Slug.Should().NotBe(second.Slug);
    }

    [HumansFact]
    public async Task CreateTeamAsync_LongNameCollisionsStayWithinTheSlugColumn()
    {
        var maxLength = TeamsDb.Model.FindEntityType(typeof(Team))!.FindProperty(nameof(Team.Slug))!.GetMaxLength()!.Value;
        var name = new string('a', maxLength - 3) + "-bc";
        var slugs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 3; i++)
        {
            var team = await _service.CreateTeamAsync(name, null, false);

            SlugHelper.IsValidKebabSlug(team.Slug, maxLength).Should().BeTrue();
            slugs.Add(team.Slug).Should().BeTrue();
            (await _service.GetTeamBySlugAsync(team.Slug))!.Name.Should().Be(name);
        }
    }

    [HumansTheory]
    [InlineData("🔥🔥")]
    [InlineData("日本のチーム")]
    public async Task UpdateTeamAsync_NonAsciiRenamePreservesTheUsableSlug(string name)
    {
        var team = SeedTeam("Original Name");
        await SaveAllAsync();
        var originalSlug = team.Slug;

        await _service.UpdateTeamAsync(team.Id, name, null, false, true);

        var read = await _service.GetTeamBySlugAsync(originalSlug);
        read.Should().NotBeNull();
        read.Name.Should().Be(name);
        read.Slug.Should().Be(originalSlug);
    }

    [HumansFact]
    public async Task CreateTeamAsync_SlugCollision_AppendsSuffix()
    {
        var first = await _service.CreateTeamAsync("Alpha", null, requiresApproval: false);
        first.Slug.Should().Be("alpha");

        var second = await _service.CreateTeamAsync("Alpha", null, requiresApproval: false);

        second.Slug.Should().Be("alpha-2");
    }

    [HumansFact]
    public async Task AddSeededMemberAsync_TeamNotFound_Throws()
    {
        var act = () => _service.AddSeededMemberAsync(
            Guid.NewGuid(), Guid.NewGuid(), TeamMemberRole.Member, Clock.GetCurrentInstant());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [HumansFact]
    public async Task AddSeededMemberAsync_SystemTeam_Throws()
    {
        var team = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        var user = SeedUser();
        await SaveAllAsync();

        var act = () => _service.AddSeededMemberAsync(
            team.Id, user.Id, TeamMemberRole.Member, Clock.GetCurrentInstant());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*cannot target system teams*");
    }

    [HumansFact]
    public async Task AddSeededMemberAsync_AlreadyMember_Throws()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var act = () => _service.AddSeededMemberAsync(
            team.Id, user.Id, TeamMemberRole.Member, Clock.GetCurrentInstant());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already a member*");
    }

    [HumansFact]
    public async Task AddSeededMemberAsync_PersistsMemberWithRoleAndJoinedAt()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        await SaveAllAsync();
        var joinedAt = Instant.FromUtc(2025, 1, 1, 0, 0);

        var result = await _service.AddSeededMemberAsync(
            team.Id, user.Id, TeamMemberRole.Coordinator, joinedAt);

        ClearAllTrackers();
        var stored = await TeamsDb.TeamMembers.AsNoTracking()
            .SingleAsync(m => m.TeamId == team.Id && m.UserId == user.Id);
        stored.Role.Should().Be(TeamMemberRole.Coordinator);
        stored.JoinedAt.Should().Be(joinedAt);
        stored.LeftAt.Should().BeNull();
        result.Id.Should().Be(stored.Id);
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_ActiveCoordinator_ReturnsTrue()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id);

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_MemberNotCoordinator_ReturnsFalse()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_LeftTeam_ReturnsFalse()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_CoordinatorOfDifferentTeam_ReturnsFalse()
    {
        var user = SeedUser();
        var teamA = SeedTeam("Alpha");
        var teamB = SeedTeam("Beta");
        SeedTeamMember(teamA.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(teamB.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_CoordinatorOfParentTeam_ReturnsTrueForChildTeam()
    {
        var user = SeedUser();
        var parent = SeedTeam("Department");
        var child = SeedTeam("SubTeam");
        child.ParentTeamId = parent.Id;
        SeedTeamMember(parent.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(child.Id, user.Id);

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_ParentMemberOnly_ReturnsFalse()
    {
        var user = SeedUser();
        var parent = SeedTeam("Department");
        var child = SeedTeam("SubTeam");
        child.ParentTeamId = parent.Id;
        SeedTeamMember(parent.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(child.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_OwnSubTeam_ReturnsTrue()
    {
        var user = SeedUser();
        var parent = SeedTeam("Department");
        var child = SeedTeam("SubTeam");
        child.ParentTeamId = parent.Id;
        var member = SeedTeamMember(child.Id, user.Id, TeamMemberRole.Coordinator);
        var roleDef = SeedTeamRoleDefinition(child.Id, isManagement: true);
        SeedTeamRoleAssignment(roleDef.Id, member.Id);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(child.Id, user.Id);

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_SiblingSubTeam_ReturnsFalse()
    {
        var user = SeedUser();
        var parent = SeedTeam("Department");
        var childA = SeedTeam("SubTeamA");
        childA.ParentTeamId = parent.Id;
        var childB = SeedTeam("SubTeamB");
        childB.ParentTeamId = parent.Id;
        var member = SeedTeamMember(childA.Id, user.Id, TeamMemberRole.Coordinator);
        var roleDef = SeedTeamRoleDefinition(childA.Id, isManagement: true);
        SeedTeamRoleAssignment(roleDef.Id, member.Id);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(childB.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_ParentDepartment_ReturnsFalse()
    {
        var user = SeedUser();
        var parent = SeedTeam("Department");
        var child = SeedTeam("SubTeam");
        child.ParentTeamId = parent.Id;
        var member = SeedTeamMember(child.Id, user.Id, TeamMemberRole.Coordinator);
        var roleDef = SeedTeamRoleDefinition(child.Id, isManagement: true);
        SeedTeamRoleAssignment(roleDef.Id, member.Id);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(parent.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task UpdateTeamPageContentAsync_NormalizesCallsToAction()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.As(_caller, SeedAdminId()).UpdateTeamPageContentAsync(
            team.Id,
            "Welcome", [
                new TeamPageCallToActionInput(" Join ", " /join ", CallToActionStyle.Primary),
                new TeamPageCallToActionInput("", "/ignored", CallToActionStyle.Secondary),
            ],
            isPublicPage: true,
            showCoordinatorsOnPublicPage: true);

        result.Succeeded.Should().BeTrue();

        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.PageContent.Should().Be("Welcome");
        stored.CallsToAction.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new CallToAction
            {
                Text = "Join",
                Url = "/join",
                Style = CallToActionStyle.Primary,
            });
        stored.IsPublicPage.Should().BeTrue();
        stored.ShowCoordinatorsOnPublicPage.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("java\nscript:alert(1)", false)]
    [InlineData("data:text/html,hello", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://example.org/join", true)]
    [InlineData("mailto:team@example.org", true)]
    [InlineData("/join", true)]
    [InlineData("../join#details", true)]
    public async Task UpdateTeamPageContentAsync_RejectsUnsafeActionUrlsWithoutChangingPage(string url, bool safe)
    {
        var team = SeedTeam("Alpha");
        team.PageContent = "Original";
        team.CallsToAction = [new CallToAction { Text = "Original", Url = "/original" }];
        await SaveAllAsync();

        var result = await _service.As(_caller, SeedAdminId()).UpdateTeamPageContentAsync(team.Id, "Changed",
            [new TeamPageCallToActionInput("Join", url, CallToActionStyle.Primary)], true, false);

        result.Succeeded.Should().Be(safe);
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.PageContent.Should().Be(safe ? "Changed" : "Original");
        stored.CallsToAction.Should().ContainSingle().Which.Url.Should().Be(safe ? url : "/original");
        if (!safe) result.ErrorMessage.Should().Contain("URL");
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UpdateTeamPageContentAsync_DependencyFailure_DoesNotExposeDiagnostics(
        bool duringWrite, bool argumentFailure)
    {
        var repo = Substitute.For<ITeamRepository>();
        var team = SeedTeam("Alpha");
        Exception failure = argumentFailure
            ? new ArgumentException("Internal persistence details", nameof(duringWrite))
            : new InvalidOperationException("Internal persistence details");
        if (duringWrite)
        {
            repo.FindForMutationAsync(team.Id, Arg.Any<CancellationToken>()).Returns(team);
            repo.UpdateTeamAsync(Arg.Any<Team>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<TeamUpdateConflict>(failure));
        }
        else
        {
            repo.FindForMutationAsync(team.Id, Arg.Any<CancellationToken>())
                .Returns(Task.FromException<Team?>(failure));
        }
        var service = new TeamService(
            repo, Substitute.For<IAuditLogService>(), Notifier,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), Substitute.For<Humans.Auth.Contracts.ISystemRoleService>(), _caller,
            new ServiceLocatorBuilder().Build(), Clock, NullLogger<TeamService>.Instance);

        var result = await service.As(_caller, Guid.NewGuid()).UpdateTeamPageContentAsync(
            team.Id, "Welcome", [], true, false);

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(true, SystemTeamType.None, 0, CallToActionStyle.Secondary, "not found")]
    [InlineData(false, SystemTeamType.None, 4, CallToActionStyle.Secondary, "A team can have at most 3 calls to action.")]
    [InlineData(false, SystemTeamType.None, 2, CallToActionStyle.Primary, "Only one primary call to action is allowed.")]
    [InlineData(false, SystemTeamType.Volunteers, 0, CallToActionStyle.Secondary, "Only departments (non-system, top-level teams) can be made public.")]
    public async Task UpdateTeamPageContentAsync_KnownRefusal_RetainsFeedback(
        bool missing, SystemTeamType teamType, int actionCount, CallToActionStyle style, string message)
    {
        var team = SeedTeam("Alpha", teamType);
        await SaveAllAsync();
        var actions = Enumerable.Range(0, actionCount)
            .Select(i => new TeamPageCallToActionInput($"Action {i}", "/join", style)).ToList();

        var result = await _service.As(_caller, SeedAdminId()).UpdateTeamPageContentAsync(
            missing ? Guid.NewGuid() : team.Id,
            "Welcome", actions, true, false);

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain(message);
    }

    [HumansFact]
    public async Task UpdateTeamAsync_TeamNotFound_Refuses()
    {
        var act = () => _service.UpdateTeamAsync(
            Guid.NewGuid(), "name", null, requiresApproval: false, isActive: true);

        (await act()).ErrorMessage.Should().Match("*not found*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_SystemTeam_UpdatesOnlyDescription()
    {
        var team = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        team.Description = "old";
        team.RequiresApproval = false;
        await SaveAllAsync();
        var originalName = team.Name;
        var originalSlug = team.Slug;

        var result = await _service.UpdateTeamAsync(
            team.Id,
            name: "Renamed",
            description: "new",
            requiresApproval: true,
            isActive: false,
            googleGroupPrefix: "vol-prefix");

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.Description.Should().Be("new");
        stored.GoogleGroupPrefix.Should().Be("vol-prefix");
        stored.Name.Should().Be(originalName);
        stored.Slug.Should().Be(originalSlug);
        stored.RequiresApproval.Should().BeFalse();
        stored.IsActive.Should().BeTrue();
        result.Team!.Description.Should().Be("new");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_ParentIsSelf_Refuses()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, parentTeamId: team.Id);

        (await act()).ErrorMessage.Should().Match("*own parent*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_TeamHasChildren_Refuses()
    {
        var parent = SeedTeam("Parent");
        var child = SeedTeam("Child");
        child.ParentTeamId = parent.Id;
        var newParent = SeedTeam("NewParent");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            parent.Id, "Parent", null, false, true, parentTeamId: newParent.Id);

        (await act()).ErrorMessage.Should().Match("*sub-teams*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_ParentNotFound_Refuses()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, parentTeamId: Guid.NewGuid());

        (await act()).ErrorMessage.Should().Match("*Parent team*not found*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_ParentIsSystemTeam_Refuses()
    {
        var team = SeedTeam("Alpha");
        var systemParent = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, parentTeamId: systemParent.Id);

        (await act()).ErrorMessage.Should().Match("*System teams cannot be parents*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_ParentAlreadyHasParent_Refuses()
    {
        var grandparent = SeedTeam("Grand");
        var parent = SeedTeam("Parent");
        parent.ParentTeamId = grandparent.Id;
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, parentTeamId: parent.Id);

        (await act()).ErrorMessage.Should().Match("*nest more than one level*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_InvalidCustomSlug_Refuses()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, customSlug: "!@#$");

        (await act()).ErrorMessage.Should().Match("*Custom slug is not valid*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_CustomSlugTakenByAnotherTeam_Refuses()
    {
        SeedTeam("Other Team");
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, customSlug: "other-team");

        (await act()).ErrorMessage.Should().Match("*already in use*");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_BlankCustomSlug_NormalizesToNull()
    {
        var team = SeedTeam("Alpha");
        team.CustomSlug = "previous-custom";
        await SaveAllAsync();

        await _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, customSlug: "");

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.CustomSlug.Should().BeNull();
    }

    [HumansTheory]
    [InlineData("Roster")]
    [InlineData("Birthdays")]
    [InlineData("Map")]
    [InlineData("My")]
    [InlineData("Sync")]
    [InlineData("Summary")]
    [InlineData("Create")]
    [InlineData("Search")]
    [InlineData("Tree")]
    public async Task UpdateTeamAsync_ReservedRenameKeepsTheExistingUrl(string name)
    {
        var team = SeedTeam("Original Name");
        await SaveAllAsync();
        var originalSlug = team.Slug;

        await _service.UpdateTeamAsync(team.Id, name, null, false, true);

        var read = await _service.GetTeamBySlugAsync(originalSlug);
        read.Should().NotBeNull();
        read.Name.Should().Be(name);
        read.Slug.Should().Be(originalSlug);
    }

    [HumansTheory]
    [InlineData("Roster")]
    [InlineData("Birthdays")]
    [InlineData("Map")]
    [InlineData("My")]
    [InlineData("Sync")]
    [InlineData("Summary")]
    [InlineData("Create")]
    [InlineData("Search")]
    [InlineData("Tree")]
    public async Task UpdateTeamAsync_ReservedCustomSlugRefusesTheUpdate(string slug)
    {
        var team = SeedTeam("Original Name");
        await SaveAllAsync();
        var originalSlug = team.Slug;

        var act = () => _service.UpdateTeamAsync(team.Id, "Changed Name", null, false, false,
            customSlug: slug, isHidden: true);

        (await act()).ErrorMessage.Should().Match("*reserved route*");
        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.Name.Should().Be("Original Name");
        stored.Slug.Should().Be(originalSlug);
        stored.CustomSlug.Should().BeNull();
        stored.IsActive.Should().BeTrue();
        stored.IsHidden.Should().BeFalse();
    }

    [HumansFact]
    public async Task UpdateTeamAsync_RenamesTeam_AndRegeneratesSlug()
    {
        var team = SeedTeam("Old Name");
        await SaveAllAsync();

        await _service.UpdateTeamAsync(
            team.Id, "Brand New Name", null, false, true);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.Name.Should().Be("Brand New Name");
        stored.Slug.Should().Be("brand-new-name");
    }

    [HumansFact]
    public async Task UpdateTeamAsync_RenameWithSlugTaken_KeepsOldSlug()
    {
        SeedTeam("Conflict");
        var team = SeedTeam("Old Name");
        await SaveAllAsync();
        var originalSlug = team.Slug;

        await _service.UpdateTeamAsync(
            team.Id, "Conflict", null, false, true);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.Name.Should().Be("Conflict");
        stored.Slug.Should().Be(originalSlug);
    }

    [HumansFact]
    public async Task UpdateTeamAsync_PersistsAllCoreFields()
    {
        var team = SeedTeam("Alpha");
        team.Description = "old";
        team.RequiresApproval = false;
        team.IsActive = true;
        team.IsPublicPage = false;
        await SaveAllAsync();

        await _service.As(_caller, SeedAdminId()).UpdateTeamAsync(
            team.Id,
            "Alpha Renamed",
            "new description",
            requiresApproval: true,
            isActive: false,
            googleGroupPrefix: "alpha-prefix",
            hasBudget: true,
            isHidden: true,
            isSensitive: true,
            isPromotedToDirectory: true);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.Description.Should().Be("new description");
        stored.RequiresApproval.Should().BeTrue();
        stored.IsActive.Should().BeFalse();
        stored.GoogleGroupPrefix.Should().Be("alpha-prefix");
        stored.HasBudget.Should().BeTrue();
        stored.IsHidden.Should().BeTrue();
        stored.IsSensitive.Should().BeTrue();
        stored.IsPromotedToDirectory.Should().BeTrue();
        stored.UpdatedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task UpdateTeamAsync_OptionalFlagsNull_LeavesExistingValues()
    {
        var team = SeedTeam("Alpha");
        team.HasBudget = true;
        team.IsHidden = true;
        team.IsSensitive = true;
        team.IsPromotedToDirectory = true;
        await SaveAllAsync();

        await _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true,
            hasBudget: null, isHidden: null, isSensitive: null, isPromotedToDirectory: null);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.HasBudget.Should().BeTrue();
        stored.IsHidden.Should().BeTrue();
        stored.IsSensitive.Should().BeTrue();
        stored.IsPromotedToDirectory.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, true, false)]
    public async Task UpdateTeamAsync_DepartmentEligibilityChange_ReconcilesActiveCoordinators(
        bool wasChild, bool becomesChild, bool wasActive, bool becomesActive)
    {
        var parent = SeedTeam("Parent");
        var team = SeedTeam("Crew");
        team.ParentTeamId = wasChild ? parent.Id : null;
        team.IsActive = wasActive;
        var coordinator = SeedUser(displayName: "Coordinator");
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var member = SeedUser(displayName: "Member");
        SeedTeamMember(team.Id, member.Id);
        var formerCoordinator = SeedUser(displayName: "Former coordinator");
        SeedTeamMember(team.Id, formerCoordinator.Id, TeamMemberRole.Coordinator,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var result = await _service.UpdateTeamAsync(
            team.Id, team.Name, team.Description, team.RequiresApproval, becomesActive,
            parentTeamId: becomesChild ? parent.Id : null);

        result.Succeeded.Should().BeTrue();
        var eligibilityChanged = (wasActive && !wasChild) != (becomesActive && !becomesChild);
        await _systemTeamSync.Received(eligibilityChanged ? 1 : 0).SyncMembershipForUserAsync(
            coordinator.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            member.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            formerCoordinator.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateTeamAsync_BecomingChild_ForcesPublicPageFalse()
    {
        var parent = SeedTeam("Parent");
        var team = SeedTeam("Alpha");
        team.IsPublicPage = true;
        team.ShowCoordinatorsOnPublicPage = true;
        await SaveAllAsync();

        await _service.UpdateTeamAsync(
            team.Id, "Alpha", null, false, true, parentTeamId: parent.Id);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.IsPublicPage.Should().BeFalse();
        stored.ShowCoordinatorsOnPublicPage.Should().BeFalse();
        stored.ParentTeamId.Should().Be(parent.Id);
    }

    // IsSensitive is written only by a global Admin. The gate is the service's,
    // not the edit controller's, so a second caller cannot set the flag around it.

    [HumansFact]
    public async Task UpdateTeamAsync_IsSensitiveChangedByNonAdmin_ThrowsAndLeavesFlag()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.As(_caller, Guid.NewGuid()).UpdateTeamAsync(
            team.Id, "Alpha", null, requiresApproval: false, isActive: true,
            isSensitive: true);

        await act.Should().ThrowAsync<AccessDeniedException>();
        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.IsSensitive.Should().BeFalse();
    }

    [HumansFact]
    public async Task UpdateTeamAsync_IsSensitiveChangedByAdmin_Writes()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        await _service.As(_caller, SeedAdminId()).UpdateTeamAsync(
            team.Id, "Alpha", null, requiresApproval: false, isActive: true,
            isSensitive: true);

        ClearAllTrackers();
        var stored = await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id);
        stored.IsSensitive.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateTeamAsync_IsSensitiveUnchanged_DoesNotRequireAdmin()
    {
        // The dev fixture seeders on ITeamSeeding pass the flag's current value; a no-op is not a write.
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.As(_caller, Guid.NewGuid()).UpdateTeamAsync(
            team.Id, "Alpha", null, requiresApproval: false, isActive: true,
            isSensitive: false);

        await act.Should().NotThrowAsync();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateTeamWithGoogleGroup_ProvisioningFails_ClearsPrefixAndWarns(bool returnsError)
    {
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns<GroupLinkResult>(_ => returnsError
                ? GroupLinkResult.Error("Workspace down")
                : throw new InvalidOperationException("Workspace down"));

        var result = await _service.CreateTeamWithGoogleGroupAsync(
            "Gate Crew", null, requiresApproval: false, googleGroupPrefix: "gate-crew");

        result.Succeeded.Should().BeTrue();
        result.GroupWarning.Should().Contain("Google Group setup failed")
            .And.Contain("Workspace down")
            .And.Contain("prefix has been cleared");
        result.Team!.GoogleGroupPrefix.Should().BeNull();
        ClearAllTrackers();
        var reloaded = await TeamsDb.Teams.SingleAsync(t => t.Id == result.Team!.Id);
        reloaded.GoogleGroupPrefix.Should().BeNull();
    }

    [HumansFact]
    public async Task CreateTeamWithGoogleGroup_AddressInUse_Warns()
    {
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.Ok());
        _groupSync.IsClaimedAsync("gate-crew@nobodies.team", Arg.Any<CancellationToken>()).Returns(true);

        var result = await _service.CreateTeamWithGoogleGroupAsync(
            "Gate Crew", null, requiresApproval: false, googleGroupPrefix: "gate-crew");

        result.Succeeded.Should().BeTrue();
        result.Team!.GoogleGroupPrefix.Should().Be("gate-crew");
        result.GroupWarning.Should().Contain("gate-crew@nobodies.team is already in use");
    }

    [HumansFact]
    public async Task CreateTeamWithGoogleGroup_ReservedName_RefusesBeforePersistenceOrProvisioning()
    {
        var result = await _service.CreateTeamWithGoogleGroupAsync("Roster", null, false,
            googleGroupPrefix: "roster");

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("reserved route");
        (await TeamsDb.Teams.CountAsync()).Should().Be(0);
        await _googleSyncService.DidNotReceive().EnsureTeamGroupAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateTeamWithGoogleGroup_NoPrefix_SkipsProvisioning()
    {
        var result = await _service.CreateTeamWithGoogleGroupAsync(
            "Quiet Crew", null, requiresApproval: false);

        result.GroupWarning.Should().BeNull();
        await _googleSyncService.DidNotReceive().EnsureTeamGroupAsync(
            Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TeamWithGoogleGroup_GroupNeedsConfirmation_ReturnsWarning(bool createTeam)
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.NeedsConfirmation("Group was deactivated.", Guid.NewGuid()));

        var result = createTeam
            ? await _service.CreateTeamWithGoogleGroupAsync(
                "New Crew", null, false, googleGroupPrefix: "new-crew")
            : await _service.UpdateTeamWithGoogleGroupAsync(
                team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive);

        result.GroupWarning.Should().Be("Group was deactivated.");
    }

    [HumansFact]
    public async Task UpdateTeamWithGoogleGroup_ConfirmedReactivation_ForwardsConfirmation()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        var inactiveResourceId = Guid.NewGuid();
        _googleSyncService.EnsureTeamGroupAsync(team.Id, cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.NeedsConfirmation("Restore this group?", inactiveResourceId));
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), confirmReactivation: true,
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.Ok());

        var result = await _service.UpdateTeamWithGoogleGroupAsync(
            team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive,
            confirmGroupReactivation: true, confirmedInactiveGroupResourceId: inactiveResourceId);

        result.Succeeded.Should().BeTrue();
        result.GroupWarning.Should().BeNull();
        await _googleSyncService.Received(1).EnsureTeamGroupAsync(
            team.Id, confirmReactivation: true, cancellationToken: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateTeamWithGoogleGroup_ConfirmationForDifferentResource_RequestsFreshConfirmation()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        var currentResourceId = Guid.NewGuid();
        _googleSyncService.EnsureTeamGroupAsync(team.Id, cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.NeedsConfirmation("Restore this group?", currentResourceId));

        var result = await _service.UpdateTeamWithGoogleGroupAsync(
            team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive,
            confirmGroupReactivation: true, confirmedInactiveGroupResourceId: Guid.NewGuid());

        result.InactiveGroupResourceId.Should().Be(currentResourceId);
        result.GroupWarning.Should().Be("Restore this group?");
        await _googleSyncService.DidNotReceive().EnsureTeamGroupAsync(
            team.Id, confirmReactivation: true, cancellationToken: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateTeamWithGoogleGroup_GroupNeedsConfirmation_ReturnsInactiveResourceId()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        var inactiveResourceId = Guid.NewGuid();
        const string warning = "Group was deactivated.";
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.NeedsConfirmation(warning, inactiveResourceId));

        var result = await _service.UpdateTeamWithGoogleGroupAsync(
            team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive);

        result.GroupWarning.Should().Be(warning);
        result.InactiveGroupResourceId.Should().Be(inactiveResourceId);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TeamWithGoogleGroup_GroupOk_NoWarning(bool createTeam)
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.Ok());

        var result = createTeam
            ? await _service.CreateTeamWithGoogleGroupAsync(
                "New Crew", null, false, googleGroupPrefix: "new-crew")
            : await _service.UpdateTeamWithGoogleGroupAsync(
                team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive);

        result.GroupWarning.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TeamWithGoogleGroup_ProvisioningReadsCommittedTeamFromWarmCache(bool createTeam)
    {
        var team = SeedTeam("Existing Crew");
        team.GoogleGroupPrefix = "old-prefix";
        await SaveAllAsync();
        using var provider = new ServiceCollection()
            .AddKeyedScoped<ITeamManagementService>(CachingTeamService.InnerServiceKey, (_, _) => _service)
            .BuildServiceProvider();
        var cached = new CachingTeamService(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingTeamService>.Instance, Substitute.For<IStringLocalizer<TeamsResource>>().AddFormatting());
        await cached.GetTeamsAsync();
        _teamCache.When(t => t.InvalidateActiveTeamsCache()).Do(_ => cached.InvalidateActiveTeamsCache());
        TeamInfo? observedTeam = null;
        _googleSyncService.EnsureTeamGroupAsync(Arg.Any<Guid>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                observedTeam = await cached.GetTeamAsync(call.Arg<Guid>());
                return GroupLinkResult.Ok();
            });

        var result = createTeam
            ? await cached.CreateTeamWithGoogleGroupAsync(
                "New Crew", null, false, googleGroupPrefix: "new-prefix")
            : await cached.UpdateTeamWithGoogleGroupAsync(
                team.Id, team.Name, team.Description, team.RequiresApproval, team.IsActive,
                googleGroupPrefix: "new-prefix");

        result.Succeeded.Should().BeTrue();
        observedTeam.Should().NotBeNull();
        observedTeam!.Id.Should().Be(result.Team!.Id);
        observedTeam.GoogleGroupPrefix.Should().Be("new-prefix");
    }

    [HumansFact]
    public async Task JoinTeamAsync_ApprovalRequiredTeam_CreatesPendingRequest()
    {
        var user = SeedUser();
        var team = SeedTeam("Gate", requiresApproval: true);
        await SaveAllAsync();

        var outcome = await _service.As(_caller, user.Id).JoinTeamAsync(team.Id, "Pick me");

        outcome.ErrorKey.Should().BeNull();
        outcome.Outcome.Should().Be(TeamJoinOutcome.RequestSubmitted);
        (await TeamsDb.TeamJoinRequests.SingleAsync())
            .UserId.Should().Be(user.Id);
        (await TeamsDb.TeamMembers.AnyAsync()).Should().BeFalse();
    }

    [HumansFact]
    public async Task JoinTeamAsync_ConcurrentRequests_CreateOnlyOnePendingRequest()
    {
        var pause = new PauseFirstJoinRequestSave();
        var options = new DbContextOptionsBuilder<TeamsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(pause).Options;
        var repository = new TeamRepository(new TestDbContextFactory<TeamsDbContext>(options));
        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Approval team",
            Slug = "approval-team",
            IsActive = true,
            RequiresApproval = true,
            SystemTeamType = SystemTeamType.None,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        await using (var seed = new TeamsDbContext(options))
        {
            seed.Teams.Add(team);
            await seed.SaveChangesAsync();
        }
        var provider = new ServiceLocatorBuilder().Build();
        TeamService NewService() => new(repository, AuditLog, Notifier,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), Substitute.For<Humans.Auth.Contracts.ISystemRoleService>(), _caller, provider, Clock,
            NullLogger<TeamService>.Instance);
        var userId = Guid.NewGuid();
        var first = NewService().As(_caller, userId).JoinTeamAsync(team.Id, "Pick me", CancellationToken.None);
        Task<TeamMembershipMutationResult> second;
        try
        {
            await Task.WhenAny(first, pause.Entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (first.IsCompleted) await first;
            pause.Entered.Task.IsCompleted.Should().BeTrue("the first join request save must be paused");
            second = NewService().RequestToJoinTeamAsync(team.Id, userId, "Pick me");
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        await Task.WhenAll(first, second);

        await using var db = new TeamsDbContext(options);
        var request = (await db.TeamJoinRequests.ToListAsync()).Should().ContainSingle().Subject;
        request.TeamId.Should().Be(team.Id);
        request.UserId.Should().Be(userId);
        request.Status.Should().Be(TeamJoinRequestStatus.Pending);
        (await first).Outcome.Should().Be(TeamJoinOutcome.RequestSubmitted);
        (await second).ErrorKey.Should().Be("Teams_Team_AlreadyPendingRequest");
    }

    private sealed class PauseFirstJoinRequestSave : SaveChangesInterceptor
    {
        private int _paused;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<TeamJoinRequest>()
                    .Any(entry => entry.State == EntityState.Added)
                && Interlocked.CompareExchange(ref _paused, 1, 0) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [HumansFact]
    public async Task JoinTeamAsync_OpenTeam_JoinsImmediately()
    {
        var user = SeedUser();
        var team = SeedTeam("Open Crew", requiresApproval: false);
        await SaveAllAsync();

        var outcome = await _service.As(_caller, user.Id).JoinTeamAsync(team.Id, message: null);

        outcome.ErrorKey.Should().BeNull();
        outcome.Outcome.Should().Be(TeamJoinOutcome.Joined);
        (await TeamsDb.TeamMembers.SingleAsync())
            .UserId.Should().Be(user.Id);
        (await TeamsDb.TeamJoinRequests.AnyAsync()).Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinTeamAsync_DeactivatedTeamCannotBeRejoined(bool requiresApproval)
    {
        var user = SeedUser();
        var team = SeedTeam("Closed Team", requiresApproval: requiresApproval);
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();
        await _service.As(_caller, SeedAdminId()).DeleteTeamAsync(team.Id);

        var result = await _service.As(_caller, user.Id).JoinTeamAsync(team.Id, "Returning");
        result.ErrorKey.Should().Be("Teams_NotFound");
        result.Outcome.Should().BeNull();

        var detail = await _pages.As(_caller, user.Id).GetTeamDetailAsync(team.Slug);
        detail.Should().NotBeNull();
        detail.CanCurrentUserJoin.Should().BeFalse();
        (await TeamsDb.TeamMembers.AsNoTracking().CountAsync(m => m.TeamId == team.Id && m.LeftAt == null)).Should().Be(0);
        (await TeamsDb.TeamJoinRequests.AsNoTracking().CountAsync(r => r.TeamId == team.Id)).Should().Be(0);
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_TeamNotFound_ReturnsRefusal()
    {
        var user = SeedUser();
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(Guid.NewGuid(), user.Id, null);

        result.ErrorKey.Should().Be("Teams_NotFound");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_SystemTeam_ReturnsRefusal()
    {
        var user = SeedUser();
        var team = SeedTeam("Volunteers", type: SystemTeamType.Volunteers, requiresApproval: true);
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(team.Id, user.Id, null);

        result.ErrorKey.Should().Be("Teams_Team_CannotJoinSystem");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_HiddenTeam_ReturnsRefusal()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", requiresApproval: true);
        team.IsHidden = true;
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(team.Id, user.Id, null);

        result.ErrorKey.Should().Be("Teams_CannotJoinHidden");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_TeamWithoutApproval_ReturnsRefusal()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(team.Id, user.Id, null);

        result.ErrorKey.Should().Be("Teams_JoinPolicyChanged");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_AlreadyHasPendingRequest_ReturnsRefusal()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedJoinRequest(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(team.Id, user.Id, null);

        result.ErrorKey.Should().Be("Teams_Team_AlreadyPendingRequest");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_AlreadyMember_ReturnsRefusal()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.RequestToJoinTeamAsync(team.Id, user.Id, null);

        result.ErrorKey.Should().Be("Teams_Team_AlreadyMember");
        result.Succeeded.Should().BeFalse();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RequestToJoinTeamAsync_HappyPath_PersistsRequestWithMessage()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", requiresApproval: true);
        await SaveAllAsync();

        var response = await _service.RequestToJoinTeamAsync(team.Id, user.Id, "Pick me");

        response.ErrorKey.Should().BeNull();
        response.Succeeded.Should().BeTrue();

        ClearAllTrackers();
        var stored = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        stored.TeamId.Should().Be(team.Id);
        stored.UserId.Should().Be(user.Id);
        stored.Message.Should().Be("Pick me");
        stored.Status.Should().Be(TeamJoinRequestStatus.Pending);
        stored.RequestedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JoinTeam_NameLookupFailure_ReturnsCommittedRequestOrMembership(bool requiresApproval)
    {
        var user = SeedUser();
        var coordinator = SeedUser(displayName: "Coordinator");
        var team = SeedTeam("Alpha", requiresApproval: requiresApproval);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();
        var userInfo = await _userService.GetUserInfoAsync(
            user.Id);
        var lookups = 0;
        _userService.GetUserInfoAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(_ => !requiresApproval && lookups++ == 0
                ? new ValueTask<UserInfo?>(userInfo)
                : ValueTask.FromException<UserInfo?>(new IOException("Name lookup failed")));

        if (requiresApproval)
        {
            var response = await _service.RequestToJoinTeamAsync(
                team.Id, user.Id, "Pick me");
            response.ErrorKey.Should().BeNull();
            response.Succeeded.Should().BeTrue();
            ClearAllTrackers();
            var request = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(
                TestContext.Current.CancellationToken);
            request.Status.Should().Be(TeamJoinRequestStatus.Pending);
            request.UserId.Should().Be(user.Id);
        }
        else
        {
            var response = await _service.JoinTeamDirectlyAsync(
                team.Id, user.Id);
            response.ErrorKey.Should().BeNull();
            response.Succeeded.Should().BeTrue();
            ClearAllTrackers();
            var member = await TeamsDb.TeamMembers.AsNoTracking().SingleAsync(
                m => m.UserId == user.Id, TestContext.Current.CancellationToken);
            member.TeamId.Should().Be(team.Id);
            await AuditLog.Received(1).LogAsync(
                TeamsAuditActions.TeamJoinedDirectly, nameof(Team), team.Id,
                $"Joined {team.Name} directly", user.Id,
                targetId: user.Id, targetType: nameof(User));
        }
    }

    [HumansFact]
    public Task RequestToJoin_RequestCancelled_FinishesNotices() => AssertNoticesFinishAsync(
        requiresApproval: true, seedRequest: false, cancelOnLookup: true, expectedNotices: 1, expectsEmail: false,
        TeamJoinRequestStatus.Pending,
        async (team, user, _, _, ct) =>
            (await _service.RequestToJoinTeamAsync(team.Id, user.Id, null, ct)).ErrorKey.Should().BeNull());

    [HumansFact]
    public Task JoinDirectly_RequestCancelled_FinishesNotices() => AssertNoticesFinishAsync(
        requiresApproval: false, seedRequest: false, cancelOnLookup: false, expectedNotices: 1, expectsEmail: true, null,
        async (team, user, _, _, ct) =>
            (await _service.JoinTeamDirectlyAsync(team.Id, user.Id, ct)).ErrorKey.Should().BeNull());

    [HumansFact]
    public Task ApproveJoinRequest_RequestCancelled_FinishesNotices() => AssertNoticesFinishAsync(
        requiresApproval: true, seedRequest: true, cancelOnLookup: false, expectedNotices: 2, expectsEmail: true, null,
        (_, _, coordinator, request, ct) =>
            _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request!.Id, null, ct));

    [HumansFact]
    public Task RejectJoinRequest_RequestCancelled_FinishesNotices() => AssertNoticesFinishAsync(
        requiresApproval: true, seedRequest: true, cancelOnLookup: false, expectedNotices: 1, expectsEmail: false,
        TeamJoinRequestStatus.Rejected,
        (_, _, coordinator, request, ct) =>
            _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request!.Id, "No space", ct));

    [HumansFact]
    public Task AddMemberToTeam_RequestCancelled_FinishesNotices() => AssertNoticesFinishAsync(
        requiresApproval: true, seedRequest: false, cancelOnLookup: false, expectedNotices: 1, expectsEmail: true, null,
        (team, user, coordinator, _, ct) =>
            _service.As(_caller, coordinator.Id).AddMemberToTeamAsync(team.Id, user.Id, ct));

    private async Task AssertNoticesFinishAsync(
        bool requiresApproval, bool seedRequest, bool cancelOnLookup, int expectedNotices, bool expectsEmail,
        TeamJoinRequestStatus? expectedRequestStatus,
        Func<Team, User, User, TeamJoinRequest?, CancellationToken, Task> act)
    {
        var user = SeedUser();
        var coordinator = SeedUser(displayName: "Coordinator");
        var team = SeedTeam("Alpha", requiresApproval: requiresApproval);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = seedRequest ? SeedJoinRequest(team.Id, user.Id) : null;
        await SaveAllAsync();
        var info = await _userService.GetUserInfoAsync(user.Id);
        using var aborted = new CancellationTokenSource();
        if (!cancelOnLookup)
            AuditLog.WhenForAnyArgs(x => x.LogAsync(null!, default!, default, default!, default(Guid)))
                .Do(_ => aborted.Cancel());
        async ValueTask<UserInfo?> LookupUserAsync(CancellationToken ct)
        {
            if (cancelOnLookup)
                await aborted.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return info;
        }
        _userService.GetUserInfoAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(call => LookupUserAsync(call.Arg<CancellationToken>()));
        _userService.GetUserInfosAsync(
                Arg.Is<IEnumerable<Guid>>(ids => ids.Contains(user.Id)), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                    new Dictionary<Guid, UserInfo> { [user.Id] = info! });
            });

        await act(team, user, coordinator, request, aborted.Token);

        aborted.IsCancellationRequested.Should().BeTrue();
        ClearAllTrackers();
        if (expectedRequestStatus is { } status)
        {
            var stored = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(
                r => r.UserId == user.Id);
            stored.Status.Should().Be(status);
        }
        else
            (await TeamsDb.TeamMembers.AnyAsync(m => m.TeamId == team.Id && m.UserId == user.Id && m.LeftAt == null)).Should().BeTrue();
        var notices = Notifier.ReceivedCalls().Where(c => c.GetArguments()[0] is NotificationSourceDefinition).ToList();
        notices.Should().HaveCount(expectedNotices);
        notices.Should().OnlyContain(c => (CancellationToken)c.GetArguments()[c.GetArguments().Length - 1]! == CancellationToken.None);
        var emails = _emailService.ReceivedCalls().Where(c => string.Equals(c.GetMethodInfo().Name, nameof(IEmailService.SendAsync), StringComparison.Ordinal)).ToList();
        emails.Should().HaveCount(expectsEmail ? 1 : 0);
        emails.Should().OnlyContain(c => (CancellationToken)c.GetArguments()[c.GetArguments().Length - 1]! == CancellationToken.None);
    }

    [HumansFact]
    public async Task RemoveMemberAsync_TeamNotFound_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        await SaveAllAsync();

        var result = await _service.As(_caller, SeedAdminId()).RemoveMemberAsync(Guid.NewGuid(), Guid.NewGuid());

        result.ErrorKey.Should().Be("Teams_RemoveMember_TeamMissing");
    }

    [HumansFact]
    public async Task RemoveMemberAsync_SystemTeam_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        var member = SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, SeedAdminId()).RemoveMemberAsync(team.Id, target.Id);

        result.ErrorKey.Should().Be("Teams_RemoveMember_SystemTeam");
        member.LeftAt.Should().BeNull();
    }

    [HumansFact]
    public async Task RemoveMemberAsync_ActorLacksPermission_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        var member = SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).RemoveMemberAsync(team.Id, target.Id);

        result.ErrorKey.Should().Be("Teams_RemoveMember_Permission");
        member.LeftAt.Should().BeNull();
    }

    [HumansFact]
    public async Task RemoveMemberAsync_TargetNotAMember_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, actor.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).RemoveMemberAsync(team.Id, target.Id);

        result.ErrorKey.Should().Be("Teams_RemoveMember_NotMember");
    }

    [HumansFact]
    public async Task RemoveMemberAsync_RegularMember_SetsLeftAt_WithoutCoordinatorSync()
    {
        var actor = SeedUser(displayName: "Actor");
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, actor.Id, TeamMemberRole.Coordinator);
        var member = SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).RemoveMemberAsync(team.Id, target.Id);

        ClearAllTrackers();
        var reloaded = await TeamsDb.TeamMembers.AsNoTracking().SingleAsync(tm => tm.Id == member.Id);
        reloaded.LeftAt.Should().Be(Clock.GetCurrentInstant());
        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            Arg.Any<Guid>(), Arg.Any<SystemTeamType>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RemoveMemberAsync_Coordinator_SyncsCoordinatorsSystemTeam()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, target.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).RemoveMemberAsync(team.Id, target.Id);

        // The coordinator-eligibility reconcile is part of the mutation.
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            target.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task RejectJoinRequestAsync_BlankReason_RefusesWithoutSideEffects(string? reason)
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, reason);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Teams_TeamAdmin_ProvideRejectionReason");
        var stored = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        stored.Status.Should().Be(TeamJoinRequestStatus.Pending);
        stored.ReviewNotes.Should().BeNull();
        stored.ReviewedByUserId.Should().BeNull();
        stored.ResolvedAt.Should().BeNull();
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RejectJoinRequestAsync_RequestNotFound_ReturnsRefusal()
    {
        var approver = SeedUser(displayName: "Approver");
        await SaveAllAsync();

        var result = await _service.As(_caller, approver.Id).RejectJoinRequestAsync(Guid.NewGuid(), "reason");

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*not found*");
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RejectJoinRequestAsync_ApproverLacksPermission_ReturnsRefusal()
    {
        var stranger = SeedUser(displayName: "Stranger");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, stranger.Id).RejectJoinRequestAsync(request.Id, "no thanks");

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*permission*");
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RejectJoinRequestAsync_RequestAlreadyApproved_ReturnsRefusal()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id, TeamJoinRequestStatus.Approved);
        await SaveAllAsync();

        var result = await _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, "late");

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*pending*");
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task ApproveJoinRequestAsync_AlreadyRejected_ReturnsRefusal()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id, TeamJoinRequestStatus.Rejected);
        await SaveAllAsync();

        var result = await _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, "late");

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*pending*");
        AuditLog.ReceivedCalls().Should().BeEmpty();
        (await _service.GetUserTeamMembershipsAsync(requester.Id))
            .Should().NotContain(m => m.TeamId == team.Id);
    }

    [HumansFact]
    public async Task RejectJoinRequestAsync_HappyPath_RecordsRejectionWithReason()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, "out of capacity");

        result.Succeeded.Should().BeTrue();
        ClearAllTrackers();
        var stored = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        stored.Status.Should().Be(TeamJoinRequestStatus.Rejected);
        stored.ReviewNotes.Should().Be("out of capacity");
        stored.ReviewedByUserId.Should().Be(coordinator.Id);
        stored.ResolvedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansTheory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task AddedMemberNotice_BlankEmail_StillDeliversInboxNotice(string address)
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        requester.UserEmails.Single().Email = address;
        requester.PreferredLanguage = "es";
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        (await _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, null)).Succeeded.Should().BeTrue();

        await _emailService.DidNotReceiveWithAnyArgs().SendAsync(default!);
        await _teamResourceService.DidNotReceiveWithAnyArgs().GetTeamResourcesAsync(default);
        Notifier.ReceivedCalls().Where(call =>
            call.GetArguments()[0] is NotificationSourceDefinition source && source == TeamsNotificationSources.TeamMemberAdded
            && ((IReadOnlyList<Guid>)call.GetArguments()[4]!).Contains(requester.Id)
            && string.Equals((string)call.GetArguments()[3]!, Notice("es", "Teams_Email_AddedToTeam_Subject", "Alpha"), StringComparison.Ordinal)).Should().ContainSingle();
    }

    [HumansTheory]
    [InlineData("normal", "es", "es")]
    [InlineData("email-prep-failure", "es", "es")]
    [InlineData("profile-lookup-failure", "es", "en")]
    [InlineData("normal", "", "en")]
    [InlineData("normal", " ", "en")]
    [InlineData("normal", "not a culture!", "en")]
    [InlineData("normal", "fr-FR", "en")]
    public async Task AddedMemberNotice_ReusesEmailRecipientLanguageAndSurvivesPreparationFailure(
        string mode, string language, string expectedCulture)
    {
        using var actorCulture = new CultureScope("fr");
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        requester.PreferredLanguage = language;
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();
        if (string.Equals(mode, "email-prep-failure", StringComparison.Ordinal))
            _teamResourceService.GetTeamResourcesAsync(team.Id, Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IReadOnlyList<GoogleResourceSnapshot>>(new IOException("Email resource lookup unavailable")));
        if (string.Equals(mode, "profile-lookup-failure", StringComparison.Ordinal))
            _userService.GetUserInfosAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.ToHashSet().SetEquals(new[] { requester.Id })), Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<IReadOnlyDictionary<Guid, UserInfo>>(new IOException("Profile lookup unavailable")));

        await _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, null);

        var args = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition source
                && source == TeamsNotificationSources.TeamMemberAdded
                && ((IReadOnlyList<Guid>)call.GetArguments()[4]!).Contains(requester.Id))
            .Single().GetArguments();
        args[3].Should().Be(Notice(expectedCulture, "Teams_Email_AddedToTeam_Subject", "Alpha"));
        args[6].Should().Be($"/Teams/{team.Slug}");
        if (string.Equals(mode, "normal", StringComparison.Ordinal))
            await _emailService.Received(1).SendAsync(
                Arg.Is<EmailMessage>(m => m.RecipientEmail == requester.Email
                    && m.Subject.EndsWith($"#{expectedCulture}", StringComparison.Ordinal)),
                Arg.Any<CancellationToken>());
        await _userService.Received(1).GetUserInfosAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.ToHashSet().SetEquals(new[] { requester.Id })), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task CoordinatorMembershipNotices_UseEachRecipientsLanguage(string language)
    {
        using var actorCulture = new CultureScope("fr");
        var coordinator = SeedUser(displayName: "Coordinator");
        coordinator.PreferredLanguage = language;
        var secondCoordinator = SeedUser(displayName: "Second coordinator");
        secondCoordinator.PreferredLanguage = language;
        var requester = SeedUser(displayName: "Requester");
        foreach (var requiresApproval in new[] { true, false })
        {
            var team = SeedTeam("Alpha", requiresApproval: requiresApproval);
            SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
            SeedTeamMember(team.Id, secondCoordinator.Id, TeamMemberRole.Coordinator);
            await SaveAllAsync();
            Notifier.ClearReceivedCalls();

            await _service.As(_caller, requester.Id).JoinTeamAsync(team.Id, null);

            var coordinatorNotices = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition
                && ((IReadOnlyList<Guid>)call.GetArguments()[4]!).Contains(coordinator.Id)).ToList();
            if (!requiresApproval)
            {
                coordinatorNotices.Should().BeEmpty();
                continue;
            }
            var args = coordinatorNotices.Single().GetArguments();
            ((IReadOnlyList<Guid>)args[4]!).Should().BeEquivalentTo([coordinator.Id, secondCoordinator.Id]);
            args[3].Should().Be(requiresApproval
                ? Notice(language, "Teams_Notification_JoinRequestSubmitted", "Alpha")
                : Notice(language, "Teams_Notification_MemberJoined", "Requester", "Alpha"));
            args[5].Should().Be(requiresApproval
                ? Notice(language, "Teams_Notification_JoinRequestSubmittedBody", "Requester", "Alpha")
                : Notice(language, "Teams_Notification_MemberJoinedBody", "Requester", "Alpha"));
            args[7].Should().Be(Notice(language, requiresApproval ? "Teams_Notification_ReviewRequest" : "Teams_Notification_ViewMembers"));
            args[6].Should().Be($"/Teams/{team.Slug}/Members");
        }
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoordinatorMembershipNotices_ContinueAfterOneLanguageFails(bool requiresApproval)
    {
        var failing = SeedUser(displayName: "Unavailable coordinator");
        failing.PreferredLanguage = "not a culture!";
        var firstSpanish = SeedUser(displayName: "First Spanish coordinator");
        firstSpanish.PreferredLanguage = "es";
        var secondSpanish = SeedUser(displayName: "Second Spanish coordinator");
        secondSpanish.PreferredLanguage = "es";
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: requiresApproval);
        foreach (var coordinator in new[] { failing, firstSpanish, secondSpanish })
            SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();
        _userService.GetUserInfoAsync(requester.Id, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);
        Notifier.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(),
                Arg.Is<IReadOnlyList<Guid>>(ids => ids.Contains(failing.Id)), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("One language dispatch failed")));

        await _service.As(_caller, requester.Id).JoinTeamAsync(team.Id, null);

        var calls = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition
            && ((IReadOnlyList<Guid>)call.GetArguments()[4]!).Any(id => id != requester.Id))
            .Select(call => call.GetArguments()).ToList();
        if (!requiresApproval)
        {
            calls.Should().BeEmpty();
            return;
        }
        calls.Should().HaveCount(2);
        var english = calls.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(failing.Id));
        english[5].Should().Be(requiresApproval
            ? "Someone has requested to join Alpha." : "Someone has joined Alpha.");
        var spanish = calls.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(firstSpanish.Id));
        ((IReadOnlyList<Guid>)spanish[4]!).Should().BeEquivalentTo([firstSpanish.Id, secondSpanish.Id]);
        spanish[5].Should().Be(Notice("es",
            requiresApproval ? "Teams_Notification_JoinRequestSubmittedBody" : "Teams_Notification_MemberJoinedBody",
            Notice("es", "Teams_Notification_Someone"), "Alpha"));
    }

    [HumansFact]
    public Task ApproveJoinRequest_LongName_NoticesKeepFullName() => AssertLongNameNoticesAsync(
        requiresApproval: true, memberExists: false, requestExists: true,
        (team, coordinator, _, request) => _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, null),
        name => [($"You've been added to {name}", null),
            ($"Your request to join {name} has been approved", $"Welcome to {name}!")]);

    [HumansFact]
    public Task RejectJoinRequest_LongName_NoticesKeepFullName() => AssertLongNameNoticesAsync(
        requiresApproval: true, memberExists: false, requestExists: true,
        (team, coordinator, _, request) => _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, "Reason"),
        name => [($"Your request to join {name} was not approved", $"Your request to join {name} was not approved.")]);

    [HumansFact]
    public Task RemoveMember_LongName_NoticesKeepFullName() => AssertLongNameNoticesAsync(
        requiresApproval: true, memberExists: true, requestExists: true,
        (team, coordinator, requester, _) => _service.As(_caller, coordinator.Id).RemoveMemberAsync(team.Id, requester.Id),
        name => [($"You were removed from {name}", null)]);

    [HumansFact]
    public Task JoinTeam_LongNameWithApproval_NoticesKeepFullName() => AssertLongNameNoticesAsync(
        requiresApproval: true, memberExists: false, requestExists: false,
        (team, _, requester, _) => _service.As(_caller, requester.Id).JoinTeamAsync(team.Id, null),
        name => [($"New join request for {name}", $"Requester has requested to join {name}.")]);

    [HumansFact]
    public Task JoinTeam_LongNameOpenTeam_NoticesKeepFullName() => AssertLongNameNoticesAsync(
        requiresApproval: false, memberExists: false, requestExists: false,
        (team, _, requester, _) => _service.As(_caller, requester.Id).JoinTeamAsync(team.Id, null),
        name => [($"You've been added to {name}", null)]);

    private async Task AssertLongNameNoticesAsync(
        bool requiresApproval, bool memberExists, bool requestExists,
        Func<Team, User, User, TeamJoinRequest, Task> act, Func<string, (string Title, string? Body)[]> expectedFor)
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var name = new string('x', 168) + "😀" + new string('x', 86);
        var team = SeedTeam(name, requiresApproval: requiresApproval);
        team.Slug = "alpha";
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        if (memberExists)
            SeedTeamMember(team.Id, requester.Id);
        if (!requestExists)
            TeamsDb.TeamJoinRequests.Remove(request);
        await SaveAllAsync();

        await act(team, coordinator, requester, request);

        var notices = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition)
            .Select(call => call.GetArguments()).ToList();
        notices.Select(args => ((string)args[3]!, (string?)args[5])).Should().BeEquivalentTo(expectedFor(name));
    }

    [HumansFact]
    public Task ApproveJoinRequest_RecipientLanguage_NoticeIsSpanish() => AssertRecipientLanguageAsync(
        memberExists: false, lookupFailure: false, TeamsNotificationSources.TeamJoinRequestDecided,
        (_, coordinator, _, request) => _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, null),
        args =>
        {
            args[3].Should().Be("Se ha aprobado tu solicitud para unirte a Alpha");
            args[5].Should().Be("¡Te damos la bienvenida a Alpha!");
            args[7].Should().Be("Ver equipo");
        });

    [HumansFact]
    public Task RejectJoinRequest_RecipientLanguage_NoticeIsSpanish() => AssertRecipientLanguageAsync(
        memberExists: false, lookupFailure: false, TeamsNotificationSources.TeamJoinRequestDecided,
        (_, coordinator, _, request) => _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, "Reason"),
        args =>
        {
            args[3].Should().Be("No se ha aprobado tu solicitud para unirte a Alpha");
            args[5].Should().Be("No se ha aprobado tu solicitud para unirte a Alpha.");
            args[7].Should().Be("Explorar equipos");
        });

    [HumansFact]
    public Task RemoveMember_RecipientLanguage_NoticeIsSpanish() => AssertRecipientLanguageAsync(
        memberExists: true, lookupFailure: false, TeamsNotificationSources.TeamMemberRemoved,
        (team, coordinator, requester, _) => _service.As(_caller, coordinator.Id).RemoveMemberAsync(team.Id, requester.Id),
        args => args[3].Should().Be("Se te ha eliminado de Alpha"));

    [HumansFact]
    public Task RejectJoinRequest_LanguageLookupFails_NoticeIsEnglish() => AssertRecipientLanguageAsync(
        memberExists: false, lookupFailure: true, TeamsNotificationSources.TeamJoinRequestDecided,
        (_, coordinator, _, request) => _service.As(_caller, coordinator.Id).RejectJoinRequestAsync(request.Id, "Reason"),
        args => args[3].Should().Be("Your request to join Alpha was not approved"));

    private async Task AssertRecipientLanguageAsync(
        bool memberExists, bool lookupFailure, NotificationSourceDefinition expectedSource,
        Func<Team, User, User, TeamJoinRequest, Task> act, Action<object?[]> assertCopy)
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        requester.PreferredLanguage = "es";
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        if (memberExists)
            SeedTeamMember(team.Id, requester.Id);
        await SaveAllAsync();
        if (lookupFailure)
            _userService.GetUserInfoAsync(requester.Id, Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<UserInfo?>(new IOException("Language lookup unavailable")));

        await act(team, coordinator, requester, request);

        var args = Notifier.ReceivedCalls()
            .Where(call => call.GetArguments()[0] is NotificationSourceDefinition source && source == expectedSource)
            .Single().GetArguments();
        ((IReadOnlyList<Guid>)args[4]!).Should().ContainSingle().Which.Should().Be(requester.Id);
        assertCopy(args);
    }

    [HumansFact]
    public async Task ApproveJoinRequestAsync_ApproverLacksPermission_ReturnsRefusal()
    {
        var stranger = SeedUser(displayName: "Stranger");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, stranger.Id).ApproveJoinRequestAsync(request.Id, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*permission*");
        AuditLog.ReceivedCalls().Should().BeEmpty();
        (await TeamsDb.TeamMembers.AnyAsync(tm => tm.UserId == requester.Id))
            .Should().BeFalse();
    }

    [HumansFact]
    public async Task ApproveJoinRequestAsync_HappyPath_AddsMemberAndAuditsApproval()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var request = SeedJoinRequest(team.Id, requester.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, coordinator.Id).ApproveJoinRequestAsync(request.Id, "welcome");

        result.Succeeded.Should().BeTrue();
        var member = result.Member!;
        member.UserId.Should().Be(requester.Id);
        member.Role.Should().Be(TeamMemberRole.Member);

        ClearAllTrackers();
        var stored = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        stored.Status.Should().Be(TeamJoinRequestStatus.Approved);
        stored.ReviewedByUserId.Should().Be(coordinator.Id);
        (await TeamsDb.TeamMembers.AsNoTracking().AnyAsync(
            tm => tm.TeamId == team.Id && tm.UserId == requester.Id && tm.LeftAt == null)).Should().BeTrue();
        await AuditLog.Received(1).LogAsync(
            TeamsAuditActions.TeamJoinRequestApproved, nameof(Team), team.Id,
            Arg.Any<string>(), coordinator.Id,
            requester.Id, nameof(User));
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_TeamNotFound_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).CreateRoleDefinitionAsync(
            Guid.NewGuid(), "Lead", null, 1, [SlotPriority.None], 0, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Team*not found*");
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_DuplicateName_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        SeedTeamRoleDefinition(team.Id, isManagement: false);
        var existingName = "Member Role";
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).CreateRoleDefinitionAsync(
            team.Id, existingName, null, 1, [SlotPriority.None], 0, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*already exists*");
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_ActorLacksPermission_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).CreateRoleDefinitionAsync(
            team.Id, "Lead", null, 1, [SlotPriority.None], 0, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*permission*");
    }

    [HumansTheory]
    [InlineData(false, -1)]
    [InlineData(false, 99)]
    [InlineData(true, -1)]
    [InlineData(true, 99)]
    public async Task RoleDefinitionWrites_UndefinedPriority_RejectWithoutChangingDefinition(bool update, int priority)
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var definition = SeedTeamRoleDefinition(team.Id, isManagement: false);
        definition.Name = "Original";
        definition.Priorities = [SlotPriority.None];
        await SaveAllAsync();

        Func<Task<TeamRoleDefinitionMutationResult>> act = update
            ? () => _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
                definition.Id, "Changed", null, 1, [(SlotPriority)priority], 0, false,
                RolePeriod.Event)
            : () => _service.As(_caller, actor.Id).CreateRoleDefinitionAsync(
                team.Id, "Changed", null, 1, [(SlotPriority)priority], 0,
                RolePeriod.Event);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*priority*");
        ClearAllTrackers();
        var stored = await TeamsDb.TeamRoleDefinitions.AsNoTracking()
            .SingleAsync();
        stored.Name.Should().Be("Original");
        stored.Priorities.Should().Equal(SlotPriority.None);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_HappyPath_PersistsDefinition()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).CreateRoleDefinitionAsync(
            team.Id, "Lead", "Lead description", 2,
            [SlotPriority.Critical, SlotPriority.Important], 5, RolePeriod.Event,
            isPublic: false);

        result.Definition!.TeamId.Should().Be(team.Id);
        result.Definition!.Name.Should().Be("Lead");
        result.Definition!.SlotCount.Should().Be(2);
        result.Definition!.SortOrder.Should().Be(5);
        result.Definition!.IsPublic.Should().BeFalse();
        result.Definition!.Period.Should().Be(RolePeriod.Event);
        result.Definition!.CreatedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_DefinitionNotFound_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
            Guid.NewGuid(), "Lead", null, 1, [SlotPriority.None], 0, false, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Role definition*not found*");
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_ActorLacksPermission_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
            def.Id, "Lead", null, 1, [SlotPriority.None], 0, false, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*permission*");
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_RenamingToExistingName_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var first = SeedTeamRoleDefinition(team.Id, isManagement: false);
        first.Name = "Original";
        var second = SeedTeamRoleDefinition(team.Id, isManagement: false);
        second.Name = "Other";
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
            second.Id, "Original", null, 1, [SlotPriority.None], 0, false, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*already exists*");
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_OmittedManagementChange_PreservesExistingValue()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: true);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
            def.Id, def.Name, null, 1, [SlotPriority.None], 0,
            isManagement: null, RolePeriod.YearRound);

        ClearAllTrackers();
        var stored = await TeamsDb.TeamRoleDefinitions.AsNoTracking().SingleAsync(d => d.Id == def.Id);
        stored.IsManagement.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_HappyPath_UpdatesAllEditableFields()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        def.Name = "Original";
        def.SortOrder = 0;
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).UpdateRoleDefinitionAsync(
            def.Id, "Renamed", "new desc", slotCount: 2,
            [SlotPriority.Critical, SlotPriority.None], sortOrder: 7,
            isManagement: false, RolePeriod.Event, isPublic: false);

        ClearAllTrackers();
        var stored = await TeamsDb.TeamRoleDefinitions.AsNoTracking().SingleAsync(d => d.Id == def.Id);
        stored.Name.Should().Be("Renamed");
        stored.Description.Should().Be("new desc");
        stored.SlotCount.Should().Be(2);
        stored.SortOrder.Should().Be(7);
        stored.IsPublic.Should().BeFalse();
        stored.Period.Should().Be(RolePeriod.Event);
        stored.UpdatedAt.Should().Be(Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task DeleteRoleDefinitionAsync_NotFound_ReturnsRefusal()
    {
        var actor = SeedUser();
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).DeleteRoleDefinitionAsync(Guid.NewGuid());

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Role definition*not found*");
    }

    [HumansFact]
    public async Task DeleteRoleDefinitionAsync_ActorLacksPermission_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).DeleteRoleDefinitionAsync(def.Id);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*permission*");
    }

    [HumansFact]
    public async Task DeleteRoleDefinitionAsync_HappyPath_RemovesDefinition()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).DeleteRoleDefinitionAsync(def.Id);

        ClearAllTrackers();
        var stored = await TeamsDb.TeamRoleDefinitions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == def.Id);
        stored.Should().BeNull();
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_DefinitionNotFound_ReturnsRefusal()
    {
        var actor = SeedUser();
        await SaveAllAsync();

        var act = () => _service.As(_caller, SeedAdminId()).ToggleRoleIsManagementAsync(Guid.NewGuid());

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Role definition*not found*");
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_NotTeamsAdmin_Throws()
    {
        var actor = SeedUser(displayName: "Actor");
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).ToggleRoleIsManagementAsync(def.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_PromotingWithAssignments_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        var holder = SeedUser(displayName: "Holder");
        var member = SeedTeamMember(team.Id, holder.Id);
        SeedTeamRoleAssignment(def.Id, member.Id);
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).ToggleRoleIsManagementAsync(def.Id);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*members are assigned*");
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_PromotingWhenAnotherManagementExists_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        SeedTeamRoleDefinition(team.Id, isManagement: true);
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var act = () => _service.As(_caller, actor.Id).ToggleRoleIsManagementAsync(def.Id);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*already marked as the management role*");
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_HappyPathPromote_FlipsIsManagement()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).ToggleRoleIsManagementAsync(def.Id);

        result.Definition!.IsManagement.Should().BeTrue();
        ClearAllTrackers();
        var stored = await TeamsDb.TeamRoleDefinitions.AsNoTracking().SingleAsync(d => d.Id == def.Id);
        stored.IsManagement.Should().BeTrue();
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_HappyPathDemote_FlipsIsManagement()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin,
            Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var def = SeedTeamRoleDefinition(team.Id, isManagement: true);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).ToggleRoleIsManagementAsync(def.Id);

        result.Definition!.IsManagement.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetTeamBySlugAsync_ExistingSlug_ReturnsTeamWithActiveMembers()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        SeedTeamMember(team.Id, SeedUser(displayName: "Left User").Id,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var info = await _service.GetTeamBySlugAsync("ALPHA");

        info.Should().NotBeNull();
        info.Id.Should().Be(team.Id);
        info.Name.Should().Be("Alpha");
        info.Members.Should().ContainSingle().Which.UserId.Should().Be(user.Id);
    }

    [HumansFact]
    public async Task GetTeamBySlugAsync_NonExistentSlug_ReturnsNull()
    {
        await SaveAllAsync();

        var result = await _service.GetTeamBySlugAsync("non-existent");

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTeamAsync_ExistingId_ReturnsTeamWithActiveMembers()
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        SeedTeamMember(team.Id, SeedUser(displayName: "Left User").Id,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        result.Should().NotBeNull();
        result.Members.Should().ContainSingle();
    }

    [HumansFact]
    public async Task GetTeamAsync_NonExistentId_ReturnsNull()
    {
        var result = await _service.GetTeamAsync(Guid.NewGuid());

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_ReturnsActiveMembershipsOnly()
    {
        var user = SeedUser();
        var teamA = SeedTeam("Alpha");
        var teamB = SeedTeam("Beta");
        SeedTeamMember(teamA.Id, user.Id);
        SeedTeamMember(teamB.Id, user.Id,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(user.Id);

        result.Should().ContainSingle();
        result[0].TeamId.Should().Be(teamA.Id);
    }

    [HumansTheory]
    [InlineData(true, SystemTeamType.None, true)]
    [InlineData(true, SystemTeamType.Volunteers, false)]
    [InlineData(true, SystemTeamType.Board, true)]
    [InlineData(false, SystemTeamType.None, false)]
    public async Task GetUserTeamsAsync_CarriesTeamFactsForProfileProjection(bool active, SystemTeamType type, bool expected)
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", type, isActive: active);
        team.IsHidden = true;
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var membership = (await _service.GetUserTeamMembershipsAsync(user.Id)).Single();

        membership.TeamName.Should().Be("Alpha");
        membership.IsActive.Should().Be(active);
        membership.IsHidden.Should().BeTrue();
        membership.SystemTeamType.Should().Be(type);
        membership.IsProfileMembership.Should().Be(expected);
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_NoMemberships_ReturnsEmpty()
    {
        var user = SeedUser();
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(user.Id);

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_Coordinator_GetsPendingCountsForManageableNonSystemTeams()
    {
        var user = SeedUser(displayName: "Coordinator");
        var managedTeam = SeedTeam("Alpha", requiresApproval: true);
        var systemTeam = SeedTeam("Volunteers", type: SystemTeamType.Volunteers, requiresApproval: true);
        SeedTeamMember(managedTeam.Id, user.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(systemTeam.Id, user.Id, TeamMemberRole.Coordinator);
        SeedJoinRequest(managedTeam.Id, SeedUser(displayName: "Requester A").Id);
        SeedJoinRequest(systemTeam.Id, SeedUser(displayName: "Requester B").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        result.Should().HaveCount(2);
        result.Single(m => string.Equals(m.TeamSlug, managedTeam.Slug, StringComparison.Ordinal)).PendingRequestCount.Should().Be(1);
        result.Single(m => string.Equals(m.TeamSlug, managedTeam.Slug, StringComparison.Ordinal)).CanLeave.Should().BeTrue();
        result.Single(m => string.Equals(m.TeamSlug, systemTeam.Slug, StringComparison.Ordinal)).PendingRequestCount.Should().Be(0);
        result.Single(m => string.Equals(m.TeamSlug, systemTeam.Slug, StringComparison.Ordinal)).CanLeave.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_BoardMember_GetsPendingCountsForRegularMemberships()
    {
        var user = SeedUser(displayName: "Board Human");
        SeedSystemRole(
            user.Id,
            RoleNames.Board,
            Clock.GetCurrentInstant() - Duration.FromDays(10));
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, user.Id);
        SeedJoinRequest(team.Id, SeedUser(displayName: "Requester").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        result.Should().ContainSingle();
        result[0].Role.Should().Be(TeamMemberRole.Member);
        result[0].PendingRequestCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetTeamDetailAsync_AnonymousViewer_OnlySeesPublicTeamCoordinatorsAndPublicChildren()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var member = SeedUser(displayName: "Member");
        var team = SeedTeam("Alpha");
        team.IsPublicPage = true;
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(team.Id, member.Id);

        var publicChild = SeedTeam("Public Child");
        publicChild.ParentTeamId = team.Id;
        publicChild.IsPublicPage = true;

        var privateChild = SeedTeam("Private Child");
        privateChild.ParentTeamId = team.Id;
        privateChild.IsPublicPage = false;

        await SaveAllAsync();

        var result = await _pages.As(_caller, null).GetTeamDetailAsync(team.Slug);

        result.Should().NotBeNull();
        result.IsAuthenticated.Should().BeFalse();
        result.Members.Select(m => m.DisplayName).Should().BeEquivalentTo(
            ["Coordinator"],
            cfg => cfg.WithStrictOrdering());
        result.ChildTeams.Select(t => t.Name).Should().BeEquivalentTo(
            ["Public Child"],
            cfg => cfg.WithStrictOrdering());
        result.CanCurrentUserManage.Should().BeFalse();
        result.RoleDefinitions.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetTeamDetailAsync_AuthenticatedCoordinator_ReturnsViewerStateMembersAndPendingCount()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var member = SeedUser(displayName: "Member");
        var requester = SeedUser(displayName: "Requester");
        var team = SeedTeam("Alpha", requiresApproval: true);
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(team.Id, member.Id);
        var pendingRequest = SeedJoinRequest(team.Id, requester.Id);
        var roleDefinition = SeedTeamRoleDefinition(team.Id, isManagement: true);

        await SaveAllAsync();

        var result = await _pages.As(_caller, coordinator.Id).GetTeamDetailAsync(team.Slug);

        result.Should().NotBeNull();
        result.IsAuthenticated.Should().BeTrue();
        result.IsCurrentUserMember.Should().BeTrue();
        result.IsCurrentUserCoordinator.Should().BeTrue();
        result.CanCurrentUserManage.Should().BeTrue();
        result.CanCurrentUserEditTeam.Should().BeFalse();
        result.CanCurrentUserJoin.Should().BeFalse();
        result.CanCurrentUserLeave.Should().BeTrue();
        result.PendingRequestCount.Should().Be(1);
        result.CurrentUserPendingRequestId.Should().BeNull();
        result.Members.Select(m => (m.DisplayName, m.Role)).Should().BeEquivalentTo(
            [("Member", TeamMemberRole.Member), ("Coordinator", TeamMemberRole.Coordinator)]);
        result.RoleDefinitions.Select(d => d.Id).Should().ContainSingle().Which.Should().Be(roleDefinition.Id);
        pendingRequest.Status.Should().Be(TeamJoinRequestStatus.Pending);
    }

    [HumansFact]
    public async Task GetPendingRequestsForTeamAsync_ReturnsPendingOnly()
    {
        var team = SeedTeam("Alpha");
        var u1 = SeedUser(displayName: "U1");
        var u2 = SeedUser(displayName: "U2");
        SeedJoinRequest(team.Id, u1.Id);
        SeedJoinRequest(team.Id, u2.Id, TeamJoinRequestStatus.Rejected);
        await SaveAllAsync();

        var result = await _service.GetPendingRequestsForTeamAsync(team.Id);

        result.Should().ContainSingle();
        result[0].UserId.Should().Be(u1.Id);
    }

    [HumansFact]
    public async Task GetPendingRequestsForTeamAsync_NoRequests_ReturnsEmpty()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.GetPendingRequestsForTeamAsync(team.Id);

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetPendingRequestsForTeamAsync_OrderedByRequestedAt()
    {
        var team = SeedTeam("Alpha");
        var u1 = SeedUser(displayName: "First");
        var u2 = SeedUser(displayName: "Second");
        var earlier = new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = u1.Id,
            Status = TeamJoinRequestStatus.Pending,
            RequestedAt = Clock.GetCurrentInstant() - Duration.FromHours(2),
        };
        TeamsDb.TeamJoinRequests.Add(earlier);
        var later = new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = u2.Id,
            Status = TeamJoinRequestStatus.Pending,
            RequestedAt = Clock.GetCurrentInstant() - Duration.FromHours(1),
        };
        TeamsDb.TeamJoinRequests.Add(later);
        await SaveAllAsync();

        var result = await _service.GetPendingRequestsForTeamAsync(team.Id);

        result[0].UserId.Should().Be(u1.Id);
        result[1].UserId.Should().Be(u2.Id);
    }

    [HumansTheory]
    [InlineData(true, false, false, "Teams_NotFound")]
    [InlineData(false, true, false, "Teams_CannotLeaveSystem")]
    [InlineData(false, false, true, "Teams_NotMember")]
    public async Task LeaveTeamAsync_ExpectedRefusal_DoesNotThrowOrRemoveMembership(
        bool teamMissing, bool systemTeam, bool callerIsStranger, string expectedKey)
    {
        var user = SeedUser();
        var team = SeedTeam("Alpha", type: systemTeam ? SystemTeamType.Volunteers : SystemTeamType.None);
        var member = SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, callerIsStranger ? Guid.NewGuid() : user.Id).LeaveTeamAsync(
            teamMissing ? Guid.NewGuid() : team.Id);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be(expectedKey);
        TeamsDb.ChangeTracker.Clear();
        (await TeamsDb.TeamMembers.SingleAsync(m => m.Id == member.Id))
            .LeftAt.Should().BeNull();
    }

    [HumansFact]
    public async Task WithdrawJoinRequestAsync_OtherMembersRequest_DoesNotThrowOrWithdraw()
    {
        var team = SeedTeam("Alpha");
        var owner = SeedUser();
        var other = SeedUser();
        var request = SeedJoinRequest(team.Id, owner.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, other.Id).WithdrawJoinRequestAsync(request.Id);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Teams_RequestNotFound");
        TeamsDb.ChangeTracker.Clear();
        (await TeamsDb.TeamJoinRequests.SingleAsync(r => r.Id == request.Id))
            .Status.Should().Be(TeamJoinRequestStatus.Pending);
    }

    [HumansFact]
    public async Task GetPendingRequestsForUserAsync_ExcludesOtherMembersAndResolvedRequests()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        var other = SeedUser();
        var pending = SeedJoinRequest(team.Id, user.Id);
        SeedJoinRequest(team.Id, other.Id);
        SeedJoinRequest(team.Id, user.Id, TeamJoinRequestStatus.Approved);
        SeedJoinRequest(team.Id, user.Id, TeamJoinRequestStatus.Rejected);
        SeedJoinRequest(team.Id, user.Id, TeamJoinRequestStatus.Withdrawn);
        await SaveAllAsync();

        var result = await _service.GetPendingRequestsForUserAsync(user.Id);

        var request = result.Should().ContainSingle().Subject;
        request.Id.Should().Be(pending.Id);
        request.UserId.Should().Be(user.Id);
        request.TeamName.Should().Be(team.Name);
        request.TeamSlug.Should().Be(team.Slug);
        await _service.As(_caller, user.Id).WithdrawJoinRequestAsync(pending.Id);
        (await _service.GetPendingRequestsForUserAsync(user.Id))
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetUserPendingRequestAsync_HasPending_ReturnsRequest()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        SeedJoinRequest(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.GetUserPendingRequestAsync(team.Id, user.Id);

        result.Should().NotBeNull();
        result.UserId.Should().Be(user.Id);
    }

    [HumansFact]
    public async Task GetUserPendingRequestAsync_NoRequest_ReturnsNull()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        await SaveAllAsync();

        var result = await _service.GetUserPendingRequestAsync(team.Id, user.Id);

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetUserPendingRequestAsync_ApprovedRequest_ReturnsNull()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser();
        SeedJoinRequest(team.Id, user.Id, TeamJoinRequestStatus.Approved);
        await SaveAllAsync();

        var result = await _service.GetUserPendingRequestAsync(team.Id, user.Id);

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTeamAsync_ReturnsOnlyActiveMembers()
    {
        var team = SeedTeam("Alpha");
        var active = SeedUser(displayName: "Active");
        var left = SeedUser(displayName: "Left");
        SeedTeamMember(team.Id, active.Id);
        SeedTeamMember(team.Id, left.Id,
            leftAt: Clock.GetCurrentInstant() - Duration.FromDays(1));
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        result.Should().NotBeNull();
        result.Members.Should().ContainSingle();
        result.Members[0].UserId.Should().Be(active.Id);
    }

    [HumansFact]
    public async Task GetTeamAsync_IncludesMemberRoleAndJoinedAt()
    {
        var team = SeedTeam("Alpha");
        var coordinator = SeedUser(displayName: "Coordinator");
        var memberEarly = SeedUser(displayName: "Early");
        var memberLate = SeedUser(displayName: "Late");
        // The active team read model preserves membership facts; presentation owns display ordering.
        var m1 = new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = coordinator.Id,
            Role = TeamMemberRole.Coordinator,
            JoinedAt = Clock.GetCurrentInstant() - Duration.FromDays(5),
        };
        var m2 = new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = memberEarly.Id,
            Role = TeamMemberRole.Member,
            JoinedAt = Clock.GetCurrentInstant() - Duration.FromDays(3),
        };
        var m3 = new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = memberLate.Id,
            Role = TeamMemberRole.Member,
            JoinedAt = Clock.GetCurrentInstant() - Duration.FromDays(1),
        };
        await TeamsDb.TeamMembers.AddRangeAsync(m1, m2, m3);
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        result.Should().NotBeNull();
        result.Members.Should().HaveCount(3);
        result.Members.Count(m => m.Role == TeamMemberRole.Member).Should().Be(2);
        result.Members.Count(m => m.Role == TeamMemberRole.Coordinator).Should().Be(1);
        result.Members.Select(m => m.UserId).Should().Contain([memberEarly.Id, memberLate.Id]);
    }

    [HumansFact]
    public async Task GetTeamAsync_IncludesUserSlice()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser(displayName: "Alice");
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        var member = result!.Members.Should().ContainSingle().Subject;
        member.DisplayName.Should().Be("Alice");
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GetTeam_ById_UsesCurrentMemberDetails(bool merged) =>
        AssertCurrentMemberDetailsAsync(merged, (cache, team) => cache.GetTeamAsync(team.Id));

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GetTeamBySlug_UsesCurrentMemberDetails(bool merged) =>
        AssertCurrentMemberDetailsAsync(merged, (cache, team) => cache.GetTeamBySlugAsync(team.Slug));

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GetTeams_UsesCurrentMemberDetails(bool merged) =>
        AssertCurrentMemberDetailsAsync(merged, async (cache, team) => (await cache.GetTeamsAsync())[team.Id]);

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GetTeamsWithParents_UsesCurrentMemberDetails(bool merged) =>
        AssertCurrentMemberDetailsAsync(merged, async (cache, team) => (await cache.GetTeamsWithParentsAsync([team.Id]))[team.Id]);

    private async Task AssertCurrentMemberDetailsAsync(
        bool merged, Func<CachingTeamService, Team, Task<TeamInfo?>> read)
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser(displayName: "Alice");
        var membership = SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();
        using var provider = new ServiceCollection()
            .AddKeyedScoped<ITeamManagementService>(CachingTeamService.InnerServiceKey, (_, _) => _service)
            .BuildServiceProvider();
        var cache = new CachingTeamService(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingTeamService>.Instance, Substitute.For<IStringLocalizer<TeamsResource>>().AddFormatting());
        var before = await cache.GetTeamAsync(team.Id);
        before!.Members.Should().ContainSingle().Which.DisplayName.Should().Be("Alice");
        var invalidations = cache.BulkInvalidations;
        team.Name = "Changed outside the cached snapshot";
        await SaveAllAsync();
        var replacement = UserInfoFixtures.FromUser(new User
        {
            Id = merged ? Guid.NewGuid() : user.Id,
            BurnerName = "Updated Human",
        }).WithEmail("updated@example.test");
        // Users keys its merge-resolved read by the requested id, even when the value is a survivor.
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [user.Id] = replacement });

        var after = await read(cache, team);

        after!.Name.Should().Be("Alpha", "Teams-owned facts still come from the warmed snapshot");
        var member = after.Members.Should().ContainSingle().Subject;
        member.DisplayName.Should().Be(replacement.BurnerName);
        member.Email.Should().Be(replacement.Email);
        member.UserId.Should().Be(user.Id);
        member.TeamMemberId.Should().Be(membership.Id);
        before.Members.Single().DisplayName.Should().Be("Alice");
        cache.BulkInvalidations.Should().Be(invalidations);
        var snapshot = (await cache.GetTeamSnapshotsAsync())[team.Id];
        snapshot.Team.Members.Should().BeEmpty();
        snapshot.Members.Should().ContainSingle().Which.UserId.Should().Be(user.Id);
    }

    [HumansFact]
    public async Task GetTeamAsync_NoMembers_ReturnsEmpty()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        result.Should().NotBeNull();
        result.Members.Should().BeEmpty();
    }

    [HumansFact(Timeout = 10000)]
    public async Task GetAdminTeamListAsync_IncludesEveryTeamBeyondFormerSummaryLimit()
    {
        for (var i = 0; i < 501; i++) SeedTeam($"Team {i}");
        await SaveAllAsync();

        var result = await _service.GetAdminTeamListAsync();

        result.Should().HaveCount(501);
    }

    [HumansFact]
    public async Task GetAdminTeamListAsync_IncludesChildRowsWithEarlierNames()
    {
        var parent = SeedTeam("Zulu parent");
        var child = SeedTeam("Alpha child");
        child.ParentTeamId = parent.Id;
        await SaveAllAsync();

        var result = await _service.GetAdminTeamListAsync();

        result.Should().Contain(t => t.Id == child.Id);
    }

    [HumansFact]
    public async Task GetAdminTeamListAsync_IncludesMemberCount()
    {
        var team = SeedTeam("Alpha");
        var active = SeedUser(displayName: "Active");
        SeedTeamMember(team.Id, active.Id);
        await SaveAllAsync();

        var result = await _service.GetAdminTeamListAsync();

        result.Single().MemberCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetAdminTeamListAsync_IncludesPendingRequestCount()
    {
        var team = SeedTeam("Alpha");
        var u1 = SeedUser(displayName: "U1");
        SeedJoinRequest(team.Id, u1.Id);
        await SaveAllAsync();

        var result = await _service.GetAdminTeamListAsync();

        result.Single().PendingRequestCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetAdminTeamListAsync_IncludesInactiveTeams()
    {
        SeedTeam("Active");
        SeedTeam("Inactive", isActive: false);
        await SaveAllAsync();

        var result = await _service.GetAdminTeamListAsync();

        result.Should().HaveCount(2);
    }

    [HumansTheory]
    [InlineData(false, null, "does not exist")]
    [InlineData(true, null, "does not exist")]
    [InlineData(false, UserState.Deleted, "deleted account")]
    [InlineData(true, UserState.Deleted, "deleted account")]
    [InlineData(false, UserState.Merged, "merged into another")]
    [InlineData(true, UserState.Merged, "merged into another")]
    public async Task MembershipGrant_InvalidPerson_DoesNotCreateFootprint(
        bool assignRole, UserState? terminalState, string expected)
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var team = SeedTeam("Alpha");
        var definition = SeedTeamRoleDefinition(team.Id, isManagement: true);
        var targetId = Guid.NewGuid();
        if (terminalState is { } state)
        {
            var target = SeedUser(displayName: "Terminal");
            targetId = target.Id;
            target.State = state;
            target.MergedAt = Clock.GetCurrentInstant();
            target.MergedToUserId = state == UserState.Merged ? Guid.NewGuid() : null;
        }
        await SaveAllAsync();

        if (assignRole)
            (await _service.As(_caller, actor.Id).AssignToRoleAsync(definition.Id, targetId))
                .Refusal.Should().Contain(expected);
        else
            (await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, targetId))
                .Refusal.Should().Contain(expected);
        (await TeamsDb.TeamMembers.CountAsync()).Should().Be(0);
        (await GoogleDb.GoogleSyncOutboxEvents.CountAsync()).Should().Be(0);
        (await TeamsDb.TeamRoleAssignments.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddMemberToTeamAsync_MergeAlias_UsesSurvivorForMembershipAndPendingRequest(bool alreadyMember)
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Survivor");
        var team = SeedTeam("Alpha");
        var sourceId = Guid.NewGuid();
        var request = SeedJoinRequest(team.Id, target.Id);
        if (alreadyMember) SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();
        _userService.GetUserInfoAsync(sourceId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(target, [], [], null)));

        if (alreadyMember)
        {
            var result = await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, sourceId);
            result.Refusal.Should().Contain("already a member");
            AuditLog.ReceivedCalls().Should().BeEmpty();
        }
        else
            (await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, sourceId))
                .Member!.UserId.Should().Be(target.Id);

        TeamsDb.ChangeTracker.Clear();
        var member = await TeamsDb.TeamMembers.AsNoTracking().SingleAsync();
        member.UserId.Should().Be(target.Id);
        var savedRequest = await TeamsDb.TeamJoinRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        savedRequest.Status.Should().Be(alreadyMember ? TeamJoinRequestStatus.Pending : TeamJoinRequestStatus.Approved);
        var outbox = await GoogleDb.GoogleSyncOutboxEvents.AsNoTracking().ToListAsync();
        if (alreadyMember) outbox.Should().BeEmpty();
        else outbox.Should().ContainSingle().Which.UserId.Should().Be(target.Id);
    }

    [HumansFact]
    public async Task AssignToRoleAsync_MergeAlias_UsesExistingSurvivorMembership()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Survivor");
        var team = SeedTeam("Alpha");
        var member = SeedTeamMember(team.Id, target.Id);
        var definition = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();
        var sourceId = Guid.NewGuid();
        _userService.GetUserInfoAsync(sourceId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(target, [], [], null)));

        var result = await _service.As(_caller, actor.Id).AssignToRoleAsync(definition.Id, sourceId);

        result.Succeeded.Should().BeTrue();
        result.Assignment!.TeamMemberId.Should().Be(member.Id);
        (await TeamsDb.TeamMembers.CountAsync()).Should().Be(1);
        (await GoogleDb.GoogleSyncOutboxEvents.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public Task AddMemberToTeamAsync_Nobody_IsDenied() =>
        AssertAddMemberAsync(false, (_, _, _) => { }, _ => _caller.AsNobody());

    [HumansFact]
    public Task AddMemberToTeamAsync_SystemCaller_IsDenied() =>
        AssertAddMemberAsync(false, (_, _, _) => { }, _ => _caller.AsSystem("test-job"));

    [HumansFact]
    public Task AddMemberToTeamAsync_PlainMember_IsDenied() =>
        AssertAddMemberAsync(false, (team, _, caller) => SeedTeamMember(team.Id, caller.Id), caller => _caller.AsUser(caller.Id));

    [HumansFact]
    public Task AddMemberToTeamAsync_OtherTeamCoordinator_IsDenied() => AssertAddMemberAsync(false,
        (_, other, caller) => SeedTeamMember(other.Id, caller.Id, TeamMemberRole.Coordinator), caller => _caller.AsUser(caller.Id));

    [HumansFact]
    public Task AddMemberToTeamAsync_Coordinator_IsAllowed() => AssertAddMemberAsync(true,
        (team, _, caller) => SeedTeamMember(team.Id, caller.Id, TeamMemberRole.Coordinator), caller => _caller.AsUser(caller.Id));

    [HumansFact]
    public Task AddMemberToTeamAsync_Admin_IsAllowed() => AssertAddMemberAsync(true,
        (_, _, caller) => SeedSystemRole(caller.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1)),
        caller => _caller.AsUser(caller.Id));

    private async Task AssertAddMemberAsync(bool allowed, Action<Team, Team, User> seedCaller, Action<User> actAs)
    {
        var team = SeedTeam("Alpha");
        var other = SeedTeam("Beta");
        var target = SeedUser(displayName: "Target");
        var callerUser = SeedUser(displayName: "Caller");
        seedCaller(team, other, callerUser);
        await SaveAllAsync();
        actAs(callerUser);

        var act = () => _service.AddMemberToTeamAsync(team.Id, target.Id);

        if (allowed)
            (await act()).Succeeded.Should().BeTrue();
        else
            await act.Should().ThrowAsync<AccessDeniedException>();
        (await TeamsDb.TeamMembers.AnyAsync(m => m.TeamId == team.Id && m.UserId == target.Id)).Should().Be(allowed);
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_CoordinatorChangesManagement_Throws()
    {
        var coordinator = SeedUser(displayName: "Coordinator");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, coordinator.Id, TeamMemberRole.Coordinator);
        var def = SeedTeamRoleDefinition(team.Id, isManagement: false);
        await SaveAllAsync();

        var act = () => _service.As(_caller, coordinator.Id).UpdateRoleDefinitionAsync(
            def.Id, def.Name, null, 1, [SlotPriority.None], 0, isManagement: true, RolePeriod.YearRound);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task AddMemberToTeamAsync_ValidUser_CreatesMembership()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, target.Id);

        result.Succeeded.Should().BeTrue();
        result.Member!.TeamId.Should().Be(team.Id);
        result.Member!.UserId.Should().Be(target.Id);
        result.Member!.Role.Should().Be(TeamMemberRole.Member);
        result.Member!.LeftAt.Should().BeNull();

        var memberInDb = await TeamsDb.TeamMembers
            .FirstOrDefaultAsync(tm => tm.TeamId == team.Id && tm.UserId == target.Id && tm.LeftAt == null);
        memberInDb.Should().NotBeNull();
    }

    [HumansFact]
    public async Task AddMemberToTeamAsync_PendingRequest_ApprovesWithMembership()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        var request = SeedJoinRequest(team.Id, target.Id);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, target.Id);

        TeamsDb.ChangeTracker.Clear();
        var saved = await TeamsDb.TeamJoinRequests.SingleAsync(r => r.Id == request.Id);
        saved.Status.Should().Be(TeamJoinRequestStatus.Approved);
        saved.ReviewedByUserId.Should().Be(actor.Id);
        saved.ReviewNotes.Should().Be("Added directly by team manager");
        saved.ResolvedAt.Should().Be(Clock.GetCurrentInstant());
        (await TeamsDb.TeamMembers.CountAsync(m => m.TeamId == team.Id && m.UserId == target.Id && m.LeftAt == null)).Should().Be(1);
    }

    [HumansFact]
    public async Task AddMemberToTeamAsync_AuditsTheAdd()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, target.Id);

        await AuditLog.Received(1).LogAsync(
            TeamsAuditActions.TeamMemberAdded, nameof(Team), team.Id,
            Arg.Any<string>(), actor.Id,
            target.Id, nameof(User));
    }

    [HumansFact]
    public async Task RemoveMemberAsync_AuditsTheRemoval()
    {
        var actor = SeedUser(displayName: "Actor");
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, actor.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();

        await _service.As(_caller, actor.Id).RemoveMemberAsync(team.Id, target.Id);

        await AuditLog.Received(1).LogAsync(
            TeamsAuditActions.TeamMemberRemoved, nameof(Team), team.Id,
            Arg.Any<string>(), actor.Id,
            target.Id, nameof(User));
    }

    [HumansFact]
    public async Task AddMemberToTeamAsync_AlreadyMember_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, target.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, target.Id);

        result.Refusal.Should().Contain("already a member");
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddMemberToTeamAsync_SystemTeam_ReturnsRefusal()
    {
        var actor = SeedUser(displayName: "Actor");
        SeedSystemRole(actor.Id, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1));
        var target = SeedUser(displayName: "Target");
        var team = SeedTeam("Volunteers", type: SystemTeamType.Volunteers);
        await SaveAllAsync();

        var result = await _service.As(_caller, actor.Id).AddMemberToTeamAsync(team.Id, target.Id);

        result.Refusal.Should().Contain("system team");
        (await TeamsDb.TeamMembers.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task LeaveTeamAsync_RemovesManagementAssignments_EndsCoordinatorStatus()
    {
        var user = SeedUser();
        var team = SeedTeam("Operations");
        var roleDefinition = SeedTeamRoleDefinition(team.Id, isManagement: true);
        var member = SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
        SeedTeamRoleAssignment(roleDefinition.Id, member.Id);
        await SaveAllAsync();

        var result = await _service.As(_caller, user.Id).LeaveTeamAsync(team.Id);

        result.Succeeded.Should().BeTrue();
        (await _service.GetUserCoordinatedTeamIdsAsync(user.Id, TestContext.Current.CancellationToken))
            .Should().NotContain(team.Id);
    }

    [HumansFact]
    public async Task GetRosterAsync_ExpandsSlotsWithPrioritiesAndAssignments()
    {
        var alphaTeam = SeedTeam("Alpha");
        var betaTeam = SeedTeam("Beta");
        var alphaMember = SeedUser(displayName: "Assigned Human");
        var alphaTeamMember = SeedTeamMember(alphaTeam.Id, alphaMember.Id);

        var alphaDefinition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = alphaTeam.Id,
            Team = alphaTeam,
            Name = "Lead",
            IsPublic = false,
            SlotCount = 2,
            Priorities = [SlotPriority.Important, SlotPriority.None],
            SortOrder = 0,
            Period = RolePeriod.YearRound,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        alphaDefinition.Assignments.Add(new TeamRoleAssignment
        {
            Id = Guid.NewGuid(),
            TeamRoleDefinitionId = alphaDefinition.Id,
            TeamMemberId = alphaTeamMember.Id,
            TeamMember = alphaTeamMember,
            SlotIndex = 0,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = Guid.NewGuid(),
        });

        var betaDefinition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = betaTeam.Id,
            Team = betaTeam,
            Name = "Greeter",
            SlotCount = 1,
            Priorities = [SlotPriority.Critical],
            SortOrder = 0,
            Period = RolePeriod.Event,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };

        var inactiveTeam = SeedTeam("Inactive");
        inactiveTeam.IsActive = false;
        var systemTeam = SeedTeam("System");
        systemTeam.SystemTeamType = SystemTeamType.Volunteers;
        await TeamsDb.TeamRoleDefinitions.AddRangeAsync(alphaDefinition, betaDefinition,
            new TeamRoleDefinition { Id = Guid.NewGuid(), TeamId = inactiveTeam.Id, Name = "Excluded inactive" },
            new TeamRoleDefinition { Id = Guid.NewGuid(), TeamId = systemTeam.Id, Name = "Excluded system" });
        await SaveAllAsync();

        var result = await _pages.GetRosterAsync(priority: null, status: null, period: null);

        result.Select(slot => (slot.TeamName, slot.RoleName, slot.SlotNumber))
            .Should().BeEquivalentTo(
            [
                ("Beta", "Greeter", 1),
                ("Alpha", "Lead", 1),
                ("Alpha", "Lead", 2),
            ]);

        var critical = result.Single(slot => string.Equals(slot.TeamName, "Beta", StringComparison.Ordinal));
        critical.IsPublic.Should().BeTrue();
        result.Where(slot => slot.RoleDefinitionId == alphaDefinition.Id).Should().OnlyContain(slot => !slot.IsPublic);
        critical.Priority.Should().Be(nameof(SlotPriority.Critical));
        result.Single(slot => string.Equals(slot.TeamName, "Alpha", StringComparison.Ordinal) && slot.SlotNumber == 1)
            .AssignedUserId.Should().Be(alphaMember.Id);
        var unprioritized = result.Single(slot => string.Equals(slot.TeamName, "Alpha", StringComparison.Ordinal) && slot.SlotNumber == 2);
        unprioritized.Priority.Should().Be(nameof(SlotPriority.None));
    }

    [HumansFact]
    public async Task GetRosterAsync_AppliesPriorityStatusAndPeriodFilters()
    {
        var team = SeedTeam("Alpha");
        var assignedUser = SeedUser(displayName: "Assigned Human");
        var assignedTeamMember = SeedTeamMember(team.Id, assignedUser.Id);

        var definition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Team = team,
            Name = "Lead",
            SlotCount = 3,
            Priorities = [SlotPriority.Critical, SlotPriority.Important, SlotPriority.Important],
            SortOrder = 0,
            Period = RolePeriod.Event,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        definition.Assignments.Add(new TeamRoleAssignment
        {
            Id = Guid.NewGuid(),
            TeamRoleDefinitionId = definition.Id,
            TeamMemberId = assignedTeamMember.Id,
            TeamMember = assignedTeamMember,
            SlotIndex = 1,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = Guid.NewGuid(),
        });

        TeamsDb.TeamRoleDefinitions.Add(definition);
        await SaveAllAsync();

        var result = await _pages.GetRosterAsync(
            priority: nameof(SlotPriority.Important),
            status: "open",
            period: nameof(RolePeriod.Event));

        result.Should().ContainSingle();
        result[0].SlotNumber.Should().Be(3);
        result[0].Priority.Should().Be(nameof(SlotPriority.Important));
        result[0].Period.Should().Be(nameof(RolePeriod.Event));
        result[0].IsFilled.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(true, false, false, "not found")]
    [InlineData(false, true, false, "system team")]
    [InlineData(false, false, true, "active sub-teams")]
    public async Task DeleteTeamAsync_Refusal_DoesNotDeactivateOrEndMemberships(
        bool teamMissing, bool systemTeam, bool hasChildren, string expectedRefusal)
    {
        var team = SeedTeam("Parent", type: systemTeam ? SystemTeamType.Volunteers : SystemTeamType.None);
        var member = SeedTeamMember(team.Id, SeedUser().Id);
        if (hasChildren)
            SeedTeam("Child").ParentTeamId = team.Id;
        await SaveAllAsync();
        var id = teamMissing ? Guid.NewGuid() : team.Id;

        var result = await _service.As(_caller, SeedAdminId()).DeleteTeamAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain(expectedRefusal);
        ClearAllTrackers();
        (await TeamsDb.Teams.AsNoTracking().SingleAsync(t => t.Id == team.Id))
            .IsActive.Should().BeTrue();
        (await TeamsDb.TeamMembers.AsNoTracking().SingleAsync(m => m.Id == member.Id))
            .LeftAt.Should().BeNull();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task DeleteTeamAsync_ClosesActiveMemberships()
    {
        var team = SeedTeam("Doomed Team");
        var alice = SeedUser(displayName: "Alice");
        var bob = SeedUser(displayName: "Bob");
        SeedTeamMember(team.Id, alice.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(team.Id, bob.Id);
        var ghost = SeedUser(displayName: "Ghost");
        SeedTeamMember(team.Id, ghost.Id, leftAt: Clock.GetCurrentInstant() - Duration.FromDays(30));
        await SaveAllAsync();

        var actor = SeedAdminId();
        (await _service.As(_caller, actor).DeleteTeamAsync(team.Id)).Succeeded.Should().BeTrue();

        // Service uses its own DbContext; detach trackers so assertions re-read
        // from the store rather than returning stale tracked entities.
        ClearAllTrackers();

        var reloaded = await TeamsDb.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == team.Id);
        reloaded!.IsActive.Should().BeFalse();

        var aliceMember = await TeamsDb.TeamMembers.AsNoTracking()
            .FirstAsync(tm => tm.TeamId == team.Id && tm.UserId == alice.Id);
        var bobMember = await TeamsDb.TeamMembers.AsNoTracking()
            .FirstAsync(tm => tm.TeamId == team.Id && tm.UserId == bob.Id);
        aliceMember.LeftAt.Should().NotBeNull();
        bobMember.LeftAt.Should().NotBeNull();
        aliceMember.LeftAt.Should().Be(Clock.GetCurrentInstant());
        bobMember.LeftAt.Should().Be(Clock.GetCurrentInstant());

        var ghostMember = await TeamsDb.TeamMembers.AsNoTracking()
            .FirstAsync(tm => tm.TeamId == team.Id && tm.UserId == ghost.Id);
        ghostMember.LeftAt.Should().Be(Clock.GetCurrentInstant() - Duration.FromDays(30));

        foreach (var userId in new[] { alice.Id, bob.Id })
        {
            await AuditLog.Received(1).LogAsync(
                TeamsAuditActions.TeamMemberRemoved, nameof(Team), team.Id,
                $"Membership ended when {team.Name} was deactivated", actor,
                targetId: userId, targetType: nameof(User));
        }
        AuditLog.ReceivedCalls().Count(c => string.Equals(c.GetMethodInfo().Name, nameof(IAuditLogService.LogAsync), StringComparison.Ordinal))
            .Should().Be(2, "already-left memberships must not receive another removal audit");
        await _service.As(_caller, actor).DeleteTeamAsync(team.Id);
        AuditLog.ReceivedCalls().Count(c => string.Equals(c.GetMethodInfo().Name, nameof(IAuditLogService.LogAsync), StringComparison.Ordinal)).Should().Be(2);

        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            alice.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            bob.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            ghost.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());

        // DeactivateResourcesForTeamAsync is intentionally NOT called from DeleteTeamAsync:
        // flipping TeamGoogleResource.IsActive here would make the next reconciliation tick
        // skip the resources and leave stale Google access in place. Deactivation happens
        // in the sync service after access has been revoked.
        await _teamResourceService.DidNotReceive().DeactivateResourcesForTeamAsync(
            Arg.Any<Guid>(), Arg.Any<GoogleResourceType?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteTeamAsync_NoActiveMembers_StillSoftDeletes()
    {
        var team = SeedTeam("Empty Team");
        await SaveAllAsync();

        await _service.As(_caller, SeedAdminId()).DeleteTeamAsync(team.Id);

        ClearAllTrackers();

        var reloaded = await TeamsDb.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == team.Id);
        reloaded!.IsActive.Should().BeFalse();

        await _teamResourceService.DidNotReceive().DeactivateResourcesForTeamAsync(
            Arg.Any<Guid>(), Arg.Any<GoogleResourceType?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApplyMemberRoleChanges_ReturnsOnlyRowsActuallyChangedAfterSave()
    {
        var team = SeedTeam("Roles");
        var changed = SeedTeamMember(team.Id, SeedUser().Id);
        var alreadyCoordinator = SeedTeamMember(team.Id, SeedUser().Id, TeamMemberRole.Coordinator);
        var departed = SeedTeamMember(team.Id, SeedUser().Id);
        departed.LeftAt = Clock.GetCurrentInstant();
        await SaveAllAsync();
        var changes = new[]
        {
            (changed.Id, TeamMemberRole.Coordinator),
            (alreadyCoordinator.Id, TeamMemberRole.Coordinator),
            (departed.Id, TeamMemberRole.Coordinator),
            (Guid.NewGuid(), TeamMemberRole.Coordinator),
        };

        var updated = await _service.ApplyMemberRoleChangesAsync(changes);

        updated.Should().Equal(changed.Id);
        await using var fresh = await TeamsDbFactory.CreateDbContextAsync();
        var roles = await fresh.TeamMembers.ToDictionaryAsync(member => member.Id, member => member.Role);
        roles[changed.Id].Should().Be(TeamMemberRole.Coordinator);
        roles[alreadyCoordinator.Id].Should().Be(TeamMemberRole.Coordinator);
        roles[departed.Id].Should().Be(TeamMemberRole.Member);
        (await _service.ApplyMemberRoleChangesAsync(changes)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetExpectedAsync_DuplicateGoogleGroupEmail_SkipsClaim()
    {
        var alice = SeedUser(displayName: "Alice");
        var bob = SeedUser(displayName: "Bob");
        var first = SeedTeam("First");
        var second = SeedTeam("Second");
        first.GoogleGroupPrefix = "shared";
        second.GoogleGroupPrefix = "shared";
        SeedTeamMember(first.Id, alice.Id);
        SeedTeamMember(second.Id, bob.Id);
        await SaveAllAsync();

        var result = await _service.GetExpectedAsync();

        result.Should().NotContainKey($"shared@{DomainConstants.GoogleGroupDomain}");
    }

    [HumansFact]
    public async Task GetExpectedAsync_GovernanceBodyTeam_IsNotClaimed()
    {
        var member = SeedUser(displayName: "Asociada");
        var board = await TeamsDb.Teams.FindAsync([SystemTeamIds.Board])
            ?? SeedTeam("Board", SystemTeamType.Board, SystemTeamIds.Board);
        board.GoogleGroupPrefix = "board";
        SeedTeamMember(board.Id, member.Id);
        await SaveAllAsync();

        (await _service.GetExpectedAsync()).Should().NotContainKey($"board@{DomainConstants.GoogleGroupDomain}");
    }

    [HumansFact]
    public async Task GetExpectedAsync_RetiredTeam_ClaimsGroupEmpty()
    {
        var team = SeedTeam("Retired");
        team.GoogleGroupPrefix = "retired";
        team.IsActive = false;
        SeedTeamMember(team.Id, SeedUser().Id);
        await SaveAllAsync();

        var result = await _service.GetExpectedAsync();

        result[$"retired@{DomainConstants.GoogleGroupDomain}"].Should().BeEmpty();
    }

    [HumansFact]
    public async Task EraseMembersAsync_RetiredTeam_DeletesMembershipHistory()
    {
        var team = SeedTeam("Low income");
        var other = SeedTeam("Other");
        var alice = SeedUser(displayName: "Alice");
        var member = SeedTeamMember(team.Id, alice.Id);
        var otherMember = SeedTeamMember(other.Id, alice.Id);
        SeedTeamRoleAssignment(SeedTeamRoleDefinition(team.Id, isManagement: false).Id, member.Id);
        TeamsDb.TeamJoinRequests.Add(new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = SeedUser().Id,
            RequestedAt = Clock.GetCurrentInstant(),
        });
        await SaveAllAsync();
        var actor = SeedAdminId();
        await _service.As(_caller, actor).DeleteTeamAsync(team.Id);

        (await _service.As(_caller, actor).EraseMembersAsync(team.Id)).Succeeded.Should().BeTrue();

        await using var stored = await TeamsDbFactory.CreateDbContextAsync();
        (await stored.TeamMembers.Where(m => m.TeamId == team.Id).ToListAsync()).Should().BeEmpty();
        (await stored.TeamJoinRequests.Where(r => r.TeamId == team.Id).ToListAsync()).Should().BeEmpty();
        (await stored.TeamRoleAssignments.ToListAsync()).Should().BeEmpty();
        (await stored.TeamMembers.SingleAsync(m => m.TeamId == other.Id)).Id.Should().Be(otherMember.Id);
        (await stored.Teams.FindAsync([team.Id])).Should().NotBeNull();
        await AuditLog.Received(1).LogAsync(
            TeamsAuditActions.TeamMembersErased, nameof(Team), team.Id,
            "Erased the membership history of Low income (2 people)", actor);
    }

    [HumansFact]
    public async Task EraseMembersAsync_ActiveTeam_Refuses()
    {
        var team = SeedTeam("Active");
        SeedTeamMember(team.Id, SeedUser().Id);
        await SaveAllAsync();

        (await _service.As(_caller, SeedAdminId()).EraseMembersAsync(team.Id)).Succeeded.Should().BeFalse();

        await using var stored = await TeamsDbFactory.CreateDbContextAsync();
        (await stored.TeamMembers.CountAsync(m => m.TeamId == team.Id)).Should().Be(1);
    }

    private TeamRoleDefinition SeedTeamRoleDefinition(Guid teamId, bool isManagement)
    {
        var definition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = teamId,
            Name = isManagement ? "Coordinator" : "Member Role",
            IsManagement = isManagement,
            SlotCount = 1,
            SortOrder = 0,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        TeamsDb.TeamRoleDefinitions.Add(definition);
        return definition;
    }

    private void SeedTeamRoleAssignment(Guid roleDefinitionId, Guid teamMemberId)
    {
        var assignment = new TeamRoleAssignment
        {
            Id = Guid.NewGuid(),
            TeamRoleDefinitionId = roleDefinitionId,
            TeamMemberId = teamMemberId,
            SlotIndex = 0,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = Guid.NewGuid(),
        };
        TeamsDb.TeamRoleAssignments.Add(assignment);
    }

    private static string Notice(string culture, string key, params object[] args)
    {
        var info = CultureInfo.GetCultureInfo(culture);
        return string.Format(info, new ResourceManager(typeof(TeamsResource)).GetString(key, info)!, args);
    }
}
