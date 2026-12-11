using Humans.Base.Extensions;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Humans.Teams.Contracts;
using Humans.Google.Services;
using Humans.Google.Tests.Infrastructure;
using Humans.Base.Enums;
using NodaTime;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using Humans.Google.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;

namespace Humans.Google.Tests;

public class EmailProvisioningServiceTests
{
    [HumansTheory]
    [InlineData("mueller", "mueller")]
    [InlineData("müller", "mueller")]
    [InlineData("Müller", "mueller")]
    [InlineData("schön", "schoen")]
    [InlineData("Ärzte", "aerzte")]
    [InlineData("straße", "strasse")]
    [InlineData("mu\u0308ller", "mueller")]
    [InlineData("Scho\u0308n", "schoen")]
    [InlineData("A\u0308rzte", "aerzte")]
    [InlineData("STRAẞE", "strasse")]
    public void SanitizeEmailPrefix_TransliteratesGermanCharacters(string input, string expected)
    {
        EmailProvisioningService.SanitizeEmailPrefix(input).Should().Be(expected);
    }

    [HumansTheory]
    [InlineData("garcía", "garcia")]
    [InlineData("café", "cafe")]
    [InlineData("naïve", "naive")]
    [InlineData("résumé", "resume")]
    [InlineData("señor", "senor")]
    public void SanitizeEmailPrefix_StripsAccentsViaNfdDecomposition(string input, string expected)
    {
        EmailProvisioningService.SanitizeEmailPrefix(input).Should().Be(expected);
    }

    [HumansTheory]
    [InlineData("müller.garcía", "mueller.garcia")]
    [InlineData("Böhm-López", "boehm-lopez")]
    [InlineData("O'Neill_9-", "o'neill_9-")]
    [InlineData("Name+tag", "name+tag")]
    public void SanitizeEmailPrefix_NormalizesAllowedCharacters(string input, string expected)
    {
        EmailProvisioningService.SanitizeEmailPrefix(input).Should().Be(expected);
    }

    [HumansFact]
    public void SanitizeEmailPrefix_ReturnsNullForNonTransliterableCharacters()
    {
        EmailProvisioningService.SanitizeEmailPrefix("田中").Should().BeNull();
    }

    [HumansFact]
    public void SanitizeEmailPrefix_ReturnsEmptyForWhitespaceOnly()
    {
        EmailProvisioningService.SanitizeEmailPrefix("   ").Should().BeEmpty();
    }

    [HumansFact]
    public void SanitizeEmailPrefix_ReturnsNullForEmbeddedSpaces()
    {
        EmailProvisioningService.SanitizeEmailPrefix("jo hn").Should().BeNull();
    }

    [HumansFact]
    public void SanitizeEmailPrefix_Whitespace_IsTrimmed()
    {
        EmailProvisioningService.SanitizeEmailPrefix("  alice  ").Should().Be("alice");
    }

    [HumansFact]
    public void SanitizeEmailPrefix_ConvertsToLowerCase()
    {
        EmailProvisioningService.SanitizeEmailPrefix("Alice").Should().Be("alice");
    }

    [HumansFact]
    public void SanitizeEmailPrefix_ReturnsNullForEmbeddedControlCharacters()
    {
        EmailProvisioningService.SanitizeEmailPrefix("te\tst").Should().BeNull();
    }

    [HumansTheory]
    [InlineData("name@other")]
    [InlineData("na..me")]
    [InlineData(".name")]
    [InlineData("name.")]
    [InlineData("abuse")]
    [InlineData("postmaster")]
    public void SanitizeEmailPrefix_RejectsInvalidWorkspaceUsernames(string prefix)
    {
        EmailProvisioningService.SanitizeEmailPrefix(prefix).Should().BeNull();
    }

    [HumansTheory]
    [InlineData("a", 64, true)]
    [InlineData("a", 65, false)]
    [InlineData("ü", 32, true)]
    [InlineData("ü", 33, false)]
    public void SanitizeEmailPrefix_LimitsTheNormalizedUsername(string character, int count, bool valid)
    {
        var result = EmailProvisioningService.SanitizeEmailPrefix(string.Concat(Enumerable.Repeat(character, count)));
        if (valid) result.Should().HaveLength(64);
        else result.Should().BeNull();
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_InvalidUsername_RejectsFirst()
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        StubTargetUser(f, userId);

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "bad@name");

        result.Success.Should().BeFalse();
        f.WorkspaceUserService.ReceivedCalls().Should().BeEmpty();
        f.UserEmailService.ReceivedCalls().Should().BeEmpty();
        f.Audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("nobody")]
    [InlineData("not-admin")]
    [InlineData("not-team-manager")]
    public async Task ProvisionNobodiesEmailAsync_CallerWithoutRight_Throws(string callerKind)
    {
        var f = BuildFixture();
        var callerId = Guid.NewGuid();
        Guid? teamId = null;
        if (string.Equals(callerKind, "nobody", StringComparison.Ordinal))
            f.Caller.AsNobody();
        else
            f.Caller.AsUser(callerId);
        if (string.Equals(callerKind, "not-admin", StringComparison.Ordinal))
            f.SystemRoles.IsUserAdminAsync(callerId, Arg.Any<CancellationToken>()).Returns(false);
        if (string.Equals(callerKind, "not-team-manager", StringComparison.Ordinal))
        {
            teamId = Guid.NewGuid();
            f.Permissions.RequireAsync(TeamsPermissions.Manage, TeamOwner.Of(teamId.Value), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new AccessDeniedException()));
        }

        var act = () => f.Service.ProvisionNobodiesEmailAsync(Guid.NewGuid(), "person", teamId);

        await act.Should().ThrowAsync<AccessDeniedException>();
        f.WorkspaceUserService.ReceivedCalls().Should().BeEmpty();
        f.UserService.ReceivedCalls().Should().BeEmpty();
    }

    // Provisioning must reject a prefix another human already uses before calling Workspace or writing.

    private sealed record ProvisioningFixture(
        EmailProvisioningService Service,
        IUserService UserService,
        IGoogleWorkspaceUserService WorkspaceUserService,
        IUserEmailService UserEmailService,
        ITeamService TeamService,
        INotificationEmitter Notifications,
        IEmailService Emails,
        IAuditLogService Audit,
        IWorkspaceIdentityManagement Identities,
        FakeCurrentUserContext Caller,
        ISystemRoleService SystemRoles,
        IPermissionService Permissions)
    {
        public EmailProvisioningService As(Guid userId)
        {
            Caller.AsUser(userId);
            return Service;
        }
    }

    private static ProvisioningFixture BuildFixture()
    {
        var userService = Substitute.For<IUserService>();
        var workspace = Substitute.For<IGoogleWorkspaceUserService>();
        var userEmail = Substitute.For<IUserEmailService>();
        userEmail.AddVerifiedEmailAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new UserEmailAddResult(Guid.NewGuid(), true, false));
        var teamService = Substitute.For<ITeamService>();
        var email = Substitute.For<IEmailService>();
        var emailMessages = TestGoogleEmails.Create();
        var notify = Substitute.For<INotificationEmitter>();
        var audit = Substitute.For<IAuditLogService>();
        var identities = Substitute.For<IWorkspaceIdentityManagement>();
        var caller = new FakeCurrentUserContext();
        // Callers here are Admins unless a test says otherwise.
        var systemRoles = Substitute.For<ISystemRoleService>();
        systemRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        var permissions = Substitute.For<IPermissionService>();

        var service = new EmailProvisioningService(
            userService, workspace, userEmail, identities, teamService,
            email, emailMessages, notify, audit, permissions, systemRoles, caller,
            NullLogger<EmailProvisioningService>.Instance);

        return new ProvisioningFixture(
            service, userService, workspace, userEmail,
            teamService, notify, email, audit, identities, caller, systemRoles, permissions);
    }

    private static UserInfo WrapInUserInfo(Guid userId, ProfileInfo profile, string language = "en", string? email = null,
        string firstName = "", string lastName = "") => UserInfo.Create(
        user: new User
        {
            Id = userId,
            FirstName = firstName,
            LastName = lastName,
            PreferredLanguage = language,
            Email = email,
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        },
        userEmails: [],
        externalLogins: [],
        profile: profile);

    private static void StubTargetUser(ProvisioningFixture f, Guid userId)
    {
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), firstName: "Target", lastName: "Two"));
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProvisionNobodiesEmailAsync_TeamScopeRequiresCurrentMembership(bool missingTeam)
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        StubTargetUser(f, userId);
        var teams = new Dictionary<Guid, TeamInfo>();
        if (!missingTeam)
            teams.Add(teamId, new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, Instant.MinValue,
                [new TeamMemberInfo(Guid.NewGuid(), Guid.NewGuid(), "Other", null, TeamMemberRole.Member, Instant.MinValue)]));
        f.TeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);

        var result = await f.As(Guid.NewGuid()).ProvisionNobodiesEmailAsync(userId, "person", teamId);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("That human is not a member of this team.");
        f.WorkspaceUserService.ReceivedCalls().Should().BeEmpty();
        await f.UserEmailService.DidNotReceiveWithAnyArgs().AddVerifiedEmailAsync(default, default!);
        f.Identities.ReceivedCalls().Should().BeEmpty();
        f.Audit.ReceivedCalls().Should().BeEmpty();
        f.Emails.ReceivedCalls().Should().BeEmpty();
        f.Notifications.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_AdditionRefused_ReportsFailure()
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        StubTargetUser(f, userId);
        f.WorkspaceUserService.GetAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);
        f.UserEmailService.AddVerifiedEmailAsync(userId, "person@nobodies.team", Arg.Any<CancellationToken>())
            .Returns(new UserEmailAddResult(Guid.Empty, false, false, "Users_EmailUpdate_AccountUnavailable"));

        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<UserEmailEditDto>());

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "person");

        result.Success.Should().BeFalse();
        await f.UserEmailService.Received(1).AddVerifiedEmailAsync(userId, "person@nobodies.team", Arg.Any<CancellationToken>());
        f.Audit.ReceivedCalls().Should().BeEmpty();
        f.Emails.ReceivedCalls().Should().BeEmpty();
        f.Notifications.ReceivedCalls().Should().BeEmpty();
        await f.UserEmailService.Received(1).GetUserEmailsAsync(userId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_DeliversCredentialsDespiteAuditFailure()
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(WrapInUserInfo(
            userId, UserFixtures.Profile(), firstName: "Person", lastName: "Test", email: "personal@example.org"));
        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<UserEmailEditDto>());
        f.WorkspaceUserService.GetAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);
        string? issuedPassword = null;
        f.WorkspaceUserService.ProvisionAccountAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                issuedPassword = call.ArgAt<string>(3);
                return Task.CompletedTask;
            });
        f.Audit.LogAsync(GoogleAuditActions.WorkspaceAccountProvisioned,
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(Task.FromException(new InvalidOperationException("Audit unavailable")));

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "person");

        result.Success.Should().BeTrue();
        issuedPassword.Should().NotBeNullOrEmpty();
        await f.Emails.Received(1).SendAsync(Arg.Is<EmailMessage>(message =>
            message.RecipientEmail == "personal@example.org" && message.HtmlBody.Contains(System.Net.WebUtility.HtmlEncode(issuedPassword))),
            Arg.Any<CancellationToken>());
        f.Notifications.ReceivedCalls().Should().ContainSingle();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProvisionNobodiesEmailAsync_CredentialsNotQueued_ReportsAccount(bool hasRecoveryEmail)
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(WrapInUserInfo(
            userId, UserFixtures.Profile(), firstName: "Person", lastName: "Test",
            email: hasRecoveryEmail ? "personal@example.org" : null));
        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<UserEmailEditDto>());
        f.WorkspaceUserService.GetAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);
        f.Emails.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Queue unavailable")));

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "person");

        result.Success.Should().BeTrue();
        result.FullEmail.Should().Be("person@nobodies.team");
        result.WarningMessage.Should().Contain("admin");
        await f.UserEmailService.Received(1).AddVerifiedEmailAsync(userId, "person@nobodies.team", Arg.Any<CancellationToken>());
        await f.Audit.Received(1).LogAsync(GoogleAuditActions.WorkspaceAccountProvisioned,
            "WorkspaceAccount", userId, Arg.Any<string>(), userId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
        var notice = f.Notifications.ReceivedCalls().Should().ContainSingle().Which.GetArguments();
        ((string)notice[5]!).Should().Contain("person@nobodies.team")
            .And.NotContain("Check your personal email");
    }

    [HumansTheory]
    [InlineData(null, "Person@NOBODIES.TEAM", null)]
    [InlineData("old@nobodies.team", "Person@NOBODIES.TEAM", null)]
    [InlineData("old@nobodies.team", "personal@example.org", "personal@example.org")]
    [InlineData("primary@example.org", "person@nobodies.team", "primary@example.org")]
    public async Task ProvisionNobodiesEmailAsync_RecoveryNeverTargetsWorkspace(
        string? primaryEmail, string oauthEmail, string? recoveryEmail)
    {
        var f = BuildFixture();
        var userId = Guid.NewGuid();
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(WrapInUserInfo(
            userId, UserFixtures.Profile(), firstName: "Person", lastName: "Test", email: oauthEmail));
        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>()).Returns(primaryEmail is null
            ? new List<UserEmailEditDto>()
            : [new UserEmailEditDto(Guid.NewGuid(), primaryEmail, IsVerified: true,
                Provider: null, ProviderKey: null, IsPrimary: true, Visibility: null,
                IsPendingVerification: false)]);
        f.WorkspaceUserService.GetAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "person");

        result.Success.Should().BeTrue();
        result.RecoveryEmail.Should().Be(recoveryEmail);
        await f.WorkspaceUserService.Received(1).ProvisionAccountAsync("person@nobodies.team", "Person", "Test",
            Arg.Any<string>(), recoveryEmail, Arg.Any<CancellationToken>());
        if (recoveryEmail is null)
            f.Emails.ReceivedCalls().Should().BeEmpty();
        else
            await f.Emails.Received(1).SendAsync(
                Arg.Is<EmailMessage>(message => message.RecipientEmail == recoveryEmail), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_OtherUsersEmail_IsRejected()
    {
        var f = BuildFixture();

        var ownerId = Guid.NewGuid();
        var targetId = Guid.NewGuid();

        StubTargetUser(f, targetId);
        f.UserEmailService.FindByAddressAsync(
                "alice@nobodies.team", false, false, Arg.Any<CancellationToken>())
            .Returns([UserEmailFixtures.Row(ownerId, "alice@nobodies.team")]);

        var result = await f.As(targetId).ProvisionNobodiesEmailAsync(targetId, "alice");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("already in use by another human");

        // No Workspace call, no email link
        await f.WorkspaceUserService.DidNotReceive().GetAccountAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
        await f.WorkspaceUserService.DidNotReceive().ProvisionAccountAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await f.UserEmailService.DidNotReceive().AddVerifiedEmailAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_TeamGroupPrefix_IsRejected()
    {
        var f = BuildFixture();

        var userId = Guid.NewGuid();
        StubTargetUser(f, userId);
        var teamId = Guid.NewGuid();
        var teamInfo = new TeamInfo(
            teamId, "Communications", null, "communications",
            IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
            RequiresApproval: false, IsPublicPage: false, IsHidden: false,
            IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
            Members: [],
            GoogleGroupPrefix: "comms");
        f.TeamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo> { [teamId] = teamInfo });

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "comms");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Google Group");
        result.ErrorMessage.Should().Contain("Communications");

        // No Workspace call, no email link
        await f.WorkspaceUserService.DidNotReceive().GetAccountAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
        await f.WorkspaceUserService.DidNotReceive().ProvisionAccountAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await f.UserEmailService.DidNotReceive().AddVerifiedEmailAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    public static TheoryData<string, string> RecipientLanguages()
    {
        var data = new TheoryData<string, string>
        {
            { "xx", CultureCatalog.DefaultCultureCode },
            { "", CultureCatalog.DefaultCultureCode },
            { " ", CultureCatalog.DefaultCultureCode },
            { "not a culture!", CultureCatalog.DefaultCultureCode },
            { "fr-FR", CultureCatalog.DefaultCultureCode },
        };
        foreach (var code in CultureCatalog.SupportedCultureCodes)
            data.Add(code, code);
        return data;
    }

    [HumansTheory]
    [MemberData(nameof(RecipientLanguages))]
    public async Task ProvisionNobodiesEmailAsync_FreePrefix_LocalizesRecipientNotice(string language, string expectedCulture)
    {
        using var actorCulture = new CultureScope("fr");
        var resources = new System.Resources.ResourceManager(typeof(GoogleResource));
        var recipientCulture = System.Globalization.CultureInfo.GetCultureInfo(expectedCulture);
        var expectedTitle = resources.GetString("Google_Email_WorkspaceCredentials_Subject", recipientCulture);
        var expectedAction = resources.GetString("Google_Notification_ViewProfile", recipientCulture);
        var f = BuildFixture();

        var userId = Guid.NewGuid();
        StubTargetUser(f, userId);
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), language, "recovery@example.com", firstName: "Person", lastName: "Test"));
        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<UserEmailEditDto>());

        f.WorkspaceUserService.GetAccountAsync(
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);
        f.WorkspaceUserService.ProvisionAccountAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "bob");

        result.Success.Should().BeTrue();
        result.FullEmail.Should().Be("bob@nobodies.team");
        await f.Emails.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.RecipientEmail == "recovery@example.com"
                && m.TemplateName == "workspace_credentials"
                && m.Subject.EndsWith($"#{expectedCulture}", StringComparison.Ordinal)
                && m.HtmlBody.Contains("bob@nobodies.team", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        var notice = f.Notifications.ReceivedCalls().Single().GetArguments();
        notice[3].Should().Be(expectedTitle);
        ((IReadOnlyList<Guid>)notice[4]!).Should().Equal(userId);
        ((string)notice[5]!).Should().Contain("bob@nobodies.team");
        notice[6].Should().Be("/Profile");
        notice[7].Should().Be(expectedAction);

        await f.WorkspaceUserService.Received(1).ProvisionAccountAsync(
            "bob@nobodies.team", "Person", "Test",
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await f.UserEmailService.Received(1).AddVerifiedEmailAsync(
            userId, "bob@nobodies.team", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_HalfCompleted_SetsWorkspaceIdentity()
    {
        // A prior failed attempt (or a manual add) left an UNVERIFIED @nobodies.team row, and
        // AddVerifiedEmailAsync short-circuits without promoting it: the service must close the
        // gap so the row ends up verified AND the workspace identity.
        var f = BuildFixture();

        var userId = Guid.NewGuid();
        var existingRowId = Guid.NewGuid();
        StubTargetUser(f, userId);
        var teamId = Guid.NewGuid();
        var team = new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
            false, false, false, false, Instant.MinValue,
            [new TeamMemberInfo(Guid.NewGuid(), userId, "Person", null, TeamMemberRole.Member, Instant.MinValue)]);
        f.TeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo> { [teamId] = team });

        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), firstName: "Person", lastName: "Test"));

        // Pre-existing UNVERIFIED row before AdminMarkVerifiedAsync runs;
        // post-verification the row reads back verified; the workspace identity
        // does not resolve to it yet, so SetAsync designates it.
        var unverifiedRow = new UserEmailEditDto(
            existingRowId, "bob@nobodies.team",
            IsVerified: false,
            Provider: null, ProviderKey: null,
            IsPrimary: false, Visibility: null,
            IsPendingVerification: true);
        var verifiedRow = unverifiedRow with { IsVerified = true, IsPendingVerification = false };

        var callCount = 0;
        f.UserEmailService.GetUserEmailsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callCount++;
                // Calls: (1) ResolveRecoveryEmailAsync before provisioning,
                // (2) post-AddVerifiedEmailAsync row lookup, (3) post-AdminMarkVerifiedAsync re-read.
                return callCount switch
                {
                    1 => new List<UserEmailEditDto> { unverifiedRow },
                    2 => new List<UserEmailEditDto> { unverifiedRow },
                    _ => new List<UserEmailEditDto> { verifiedRow },
                };
            });

        f.WorkspaceUserService.GetAccountAsync(
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WorkspaceUserAccount?)null);
        f.WorkspaceUserService.ProvisionAccountAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "bob", teamId);

        result.Success.Should().BeTrue();

        // The unverified row must be promoted to verified via the service surface.
        await f.UserEmailService.Received(1).AdminMarkVerifiedAsync(
            userId, existingRowId, userId, Arg.Any<CancellationToken>());

        // And then designated as the workspace identity.
        await f.Identities.Received(1).SetAsync(
            userId, "bob@nobodies.team", userId, Arg.Any<CancellationToken>());
    }

    // Tombstone guard: a merge or GDPR deletion must not let a real Workspace account be
    // provisioned under an archived id.

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_MergedAwayId_IsRejected()
    {
        var f = BuildFixture();

        var mergedAwayId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        f.UserService.GetUserInfoAsync(mergedAwayId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(survivorId, UserFixtures.Profile(), firstName: "Survivor", lastName: "Two"));

        var result = await f.As(mergedAwayId).ProvisionNobodiesEmailAsync(mergedAwayId, "bob");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("User not found.");

        await f.WorkspaceUserService.DidNotReceive().ProvisionAccountAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ProvisionNobodiesEmailAsync_RejectsGdprAnonymizedTombstone()
    {
        var f = BuildFixture();

        var userId = Guid.NewGuid();
        var tombstone = UserInfo.Create(
            user: new User
            {
                Id = userId,
                DisplayName = UserInfo.GdprAnonymizedBurnerName,
                // The erasure path's minted tombstone address is what marks a row erased; the
                // name sentinel alone is a name a member could type.
                Email = $"deleted-{userId:N}@deleted.local",
                PreferredLanguage = "en",
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                FirstName = "Merged",
                LastName = "User",
            },
            userEmails: [],
            externalLogins: [],
            profile: UserFixtures.Profile());
        f.UserService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(tombstone);

        var result = await f.As(userId).ProvisionNobodiesEmailAsync(userId, "bob");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("User not found.");

        await f.WorkspaceUserService.DidNotReceive().ProvisionAccountAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
