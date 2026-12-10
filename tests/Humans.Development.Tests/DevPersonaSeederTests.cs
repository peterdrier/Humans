using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Auth.Contracts;
using AwesomeAssertions;
using Humans.CityPlanning.Contracts;
using Humans.Camps.Contracts;
using Humans.Consent.Contracts;
using Humans.Onboarding.Contracts;
using Humans.Users.Contracts;
using Humans.Teams.Contracts;
using Humans.Roles.Contracts;
using Humans.Base.Enums;
using Humans.Development.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Development.Tests;

/// <summary>
/// Covers the persona repair invariant: personas hold governance roles, and the
/// nightly SuspendNonCompliantMembersJob suspends them otherwise, so EnsureActiveAsync
/// must submit missing consents through the canonical consent path and lift a consent
/// suspension, on every dev sign-in, idempotently.
/// </summary>
public class DevPersonaSeederTests
{
    private readonly IAccountProvisioningService _provisioning = Substitute.For<IAccountProvisioningService>();
    private readonly IProfileEditorService _profileEditor = Substitute.For<IProfileEditorService>();
    private readonly IUserEmailService _userEmails = Substitute.For<IUserEmailService>();
    private readonly IContactFieldService _contactFields = Substitute.For<IContactFieldService>();
    private readonly ISystemRoleWrite _roleAssignments = Substitute.For<ISystemRoleWrite>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ITeamWrite _teamsWrite = Substitute.For<ITeamWrite>();
    private readonly ITeamSeeding _teamSeeding = Substitute.For<ITeamSeeding>();
    private readonly IRoleSeeding _roleSeeding = Substitute.For<IRoleSeeding>();
    private readonly ISystemTeamSync _systemTeamSync = Substitute.For<ISystemTeamSync>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IUserWrite _userWrite = Substitute.For<IUserWrite>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly ICampSeeding _campSeeding = Substitute.For<ICampSeeding>();
    private readonly ICampRoleSeeding _campRoles = Substitute.For<ICampRoleSeeding>();
    private readonly IConsentSubmission _consents = Substitute.For<IConsentSubmission>();
    private readonly IConsentService _consentReads = Substitute.For<IConsentService>();
    private readonly IHumanLifecycleService _humanLifecycle = Substitute.For<IHumanLifecycleService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 7, 13, 12, 0));

    public DevPersonaSeederTests()
    {
        _provisioning.CreateAccountAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<Instant?>())
            .Returns(Array.Empty<string>());
        _userEmails.AddVerifiedEmailAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new UserEmailAddResult(Guid.NewGuid(), true, false));
        _profileEditor.SaveProfileAsync(Arg.Any<Guid>(), Arg.Any<ProfileSaveRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProfileEditResult(true));
    }

    private DevPersonaSeeder BuildSut() =>
        new(
            _provisioning,
            _profileEditor,
            _userEmails,
            _contactFields,
            _roleAssignments,
            _teams,
            _teamsWrite,
            _teamSeeding,
            _roleSeeding,
            _systemTeamSync,
            _users,
            _userWrite,
            _camps,
            _campSeeding,
            _campRoles,
            _consents,
            _consentReads,
            _humanLifecycle,
            _clock,
            Options.Create(new CityPlanningOptions()),
            new RoleCatalog(new RoleDefinition[]
            {
                new(RoleNames.Admin, "Admin", "", ""),
                new(RoleNames.Board, "Board", "", ""),
            }),
            NullLogger<DevPersonaSeeder>.Instance);

    private static UserInfo NamedUserInfo(Guid userId, UserState state) =>
        UserInfo.Create(
            new User { Id = userId, DisplayName = "Dev Board", State = state, BurnerName = "Dev Board", FirstName = "Dev", LastName = "Board" },
            [], [],
            profile: UserFixtures.Profile());

    private static ConsentProgress Snapshot(params Guid[] missingVersionIds) => new(missingVersionIds.Length, missingVersionIds);

    [HumansFact]
    public async Task EnsureActiveAsync_MissingConsents_SubmitsEach()
    {
        var userId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Suspended)));
        _consentReads.GetConsentProgressAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Snapshot(v1, v2));
        _consents.SubmitConsentAsync(userId, Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ConsentSubmitResult(true));
        _humanLifecycle.RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new OnboardingResult(true));

        await BuildSut().EnsureActiveAsync(userId);

        await _consents.Received(1).SubmitConsentAsync(
            userId, v1, true, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _consents.Received(1).SubmitConsentAsync(
            userId, v2, true, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _humanLifecycle.Received(1).RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>());
        // Volunteers admission is name + consents and SubmitConsentAsync does not provision
        // membership — the repair must re-sync or the persona stays out until the nightly job.
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            userId, SystemTeamType.Volunteers, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureActiveAsync_NothingMissing_StillLiftsConsentSuspension()
    {
        // The required-document set can shrink after a suspension: nothing is missing
        // anymore, but the profile is still Suspended. The repair must not depend on a
        // consent submit to trigger the restore.
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Suspended)));
        _consentReads.GetConsentProgressAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Snapshot());
        _humanLifecycle.RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new OnboardingResult(true));

        await BuildSut().EnsureActiveAsync(userId);

        await _consents.DidNotReceive().SubmitConsentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _humanLifecycle.Received(1).RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>());
        // Was suspended → the (nightly) suspension flow removed Volunteers membership; re-sync.
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            userId, SystemTeamType.Volunteers, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureActiveAsync_AlreadyActiveNothingMissing_DoesNotResyncVolunteers()
    {
        // The steady-state login (persona healthy) must not churn team sync on every hit.
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Active)));
        _consentReads.GetConsentProgressAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Snapshot());
        _humanLifecycle.RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new OnboardingResult(true));

        await BuildSut().EnsureActiveAsync(userId);

        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            Arg.Any<Guid>(), Arg.Any<SystemTeamType>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureActiveAsync_RestoreFails_DoesNotResyncVolunteers()
    {
        // A still-suspended user is ineligible, and a single-user Volunteers sync REMOVES
        // ineligible members — never sync when the restore did not succeed.
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Suspended)));
        _consentReads.GetConsentProgressAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Snapshot());
        _humanLifecycle.RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new OnboardingResult(false, "NotFound"));

        await BuildSut().EnsureActiveAsync(userId);

        await _systemTeamSync.DidNotReceive().SyncMembershipForUserAsync(
            Arg.Any<Guid>(), Arg.Any<SystemTeamType>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureActiveAsync_ProfilelessOrBlankNames_SkipsRepair()
    {
        // Guest personas have no profile; the No-Name persona has blanked legal names.
        // Neither can consent (Stub gate in SubmitConsentAsync) and neither holds a
        // governance role, so the suspend job never targets them — skip entirely.
        var profileless = Guid.NewGuid();
        _users.GetUserInfoAsync(profileless, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = profileless, DisplayName = "Dev Guest" },
                [], [], profile: null)));

        await BuildSut().EnsureActiveAsync(profileless);

        await _consentReads.DidNotReceive().GetConsentProgressAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _consents.DidNotReceive().SubmitConsentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _humanLifecycle.DidNotReceive().RestoreConsentSuspensionAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsurePersonaAsync_ExistingPersona_RunsActiveRepair()
    {
        // An existing persona that drifted non-Active is repaired on the existing-persona path.
        var userId = DevPersonaSeeder.PersonaGuid("board");
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Suspended)));
        _consentReads.GetConsentProgressAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Snapshot(Guid.NewGuid()));
        _consents.SubmitConsentAsync(userId, Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ConsentSubmitResult(true));
        _humanLifecycle.RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new OnboardingResult(true));

        var resolved = await BuildSut().EnsurePersonaAsync("board", "Board", userId);

        resolved.Should().Be(userId);
        await _provisioning.DidNotReceiveWithAnyArgs().CreateAccountAsync(default, default!, default);
        await _consents.Received(1).SubmitConsentAsync(
            userId, Arg.Any<Guid>(), true, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _humanLifecycle.Received(1).RestoreConsentSuspensionAsync(userId, Arg.Any<CancellationToken>());
        await _userWrite.Received(1).MarkFakeAsync(userId, userId, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsurePersonaAsync_ExistingGuest_StaysUnmarked()
    {
        // Guests exist to run onboarding end to end, Consent Coordinator review included.
        var userId = DevPersonaSeeder.PersonaGuid("guest");
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = userId, DisplayName = "Dev Guest" }, [], [], profile: null)));

        await BuildSut().EnsurePersonaAsync("guest", "Guest", userId);

        await _userWrite.DidNotReceive().MarkFakeAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureFreshGuestAsync_EachCall_MintsANewProfilelessUser()
    {
        // Parallel testers must never share one guest account.
        var created = new List<Guid>();
        _provisioning.CreateAccountAsync(Arg.Do<Guid>(created.Add), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<Instant?>())
            .Returns(Array.Empty<string>());
        var sut = BuildSut();

        var first = await sut.EnsureFreshGuestAsync("Guest (No Profile)");
        var second = await sut.EnsureFreshGuestAsync("Guest (No Profile)");

        first.Should().NotBe(second);
        created.Should().Equal(first, second);
        await _profileEditor.DidNotReceive().SaveProfileAsync(
            Arg.Any<Guid>(), Arg.Any<ProfileSaveRequest>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EnsureCoordinatorTeamsAsync_Department_SeedsRolesCoordinator()
    {
        var coordinator = Guid.NewGuid();
        var department = Team("dev-test-department");
        _teams.GetTeamBySlugAsync("dev-test-department", Arg.Any<CancellationToken>()).Returns(department);
        _teams.GetTeamBySlugAsync("dev-test-subteam", Arg.Any<CancellationToken>()).Returns(Team("dev-test-subteam"));

        await BuildSut().EnsureCoordinatorTeamsAsync(coordinator);

        await _roleSeeding.Received(1).SeedCoordinatorsAsync(
            TeamOwner.Of(department.Id), Arg.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { coordinator })),
            Arg.Any<CancellationToken>());
    }

    private static TeamInfo Team(string slug) =>
        new(
            Guid.NewGuid(), slug, null, slug, IsActive: true, IsSystemTeam: false, SystemTeamType.None, RequiresApproval: true,
            IsPublicPage: true, IsHidden: false, IsPromotedToDirectory: false, CreatedAt: Instant.FromUtc(2026, 1, 1, 0, 0),
            Members: []);

    [HumansFact]
    public async Task ResetLegalNamesAsync_KeepsBurnerName()
    {
        // The no-name persona must hit the onboarding name gate on every sign-in.
        var userId = DevPersonaSeeder.PersonaGuid("no-name");
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(NamedUserInfo(userId, UserState.Active)));

        await BuildSut().ResetLegalNamesAsync(userId);

        await _profileEditor.Received(1).SaveProfileAsync(
            userId,
            Arg.Is<ProfileSaveRequest>(r =>
                r.BurnerName == "Dev Board" && r.FirstName.Length == 0 && r.LastName.Length == 0),
            Arg.Any<CancellationToken>());
    }
}
