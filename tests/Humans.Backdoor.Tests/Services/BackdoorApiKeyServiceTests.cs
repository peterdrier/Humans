using Humans.Testing;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Backdoor.Data;
using Humans.Backdoor.Domain;
using Humans.Backdoor.Services;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Permissions.Contracts;
using Humans.Tasks.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Backdoor.Tests.Services;

/// <summary>
/// The key lifecycle: who may hold one, what the database keeps, and what the caller gets
/// back.
/// </summary>
public class BackdoorApiKeyServiceTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 8, 24, 10, 0);

    private readonly IBackdoorApiKeyRepository _repository = Substitute.For<IBackdoorApiKeyRepository>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IAuthorizationService _authorization = Substitute.For<IAuthorizationService>();
    private readonly BackdoorApiKeyService _sut;

    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();

    public BackdoorApiKeyServiceTests()
    {
        _sut = new BackdoorApiKeyService(
            _repository, _roles, _permissions, _users, _audit, new FakeClock(Now), _authorization,
            NullLogger<BackdoorApiKeyService>.Instance);
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(call => call.Arg<ClaimsPrincipal>().IsInRole(RoleNames.Admin)
                || (string.Equals(call.Arg<string>(), PolicyNames.BoardOrAdmin, StringComparison.Ordinal) && call.Arg<ClaimsPrincipal>().IsInRole(RoleNames.Board))
                ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        MakeEligible(_actor);
        _permissions.GetOwnersAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
    }

    private static ClaimsPrincipal Principal(Guid userId, params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            .. roles.Select(role => new Claim(ClaimTypes.Role, role))], "test"));

    [HumansFact]
    public async Task Create_BoardForOther_IsRefused()
    {
        MakeEligible(_owner);

        var result = await _sut.CreateAsync(_owner, "laptop", Principal(_actor, RoleNames.Board));

        result.Error.Should().Be(BackdoorKeyError.NotAllowed);
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Rotate_BoardForOther_IsRefused()
    {
        var key = ExistingKey();
        MakeEligible(key.UserId);
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);

        var result = await _sut.RotateAsync(key.Id, Principal(_actor, RoleNames.Board));

        result.Error.Should().Be(BackdoorKeyError.NotAllowed);
        await _repository.DidNotReceiveWithAnyArgs().RotateAsync(default, default, default, default!);
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Revoke_BoardForOther_IsRefused()
    {
        var key = ExistingKey();
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);

        var error = await _sut.RevokeAsync(key.Id, Principal(_actor, RoleNames.Board));

        error.Should().Be(BackdoorKeyError.NotAllowed);
        await _repository.DidNotReceiveWithAnyArgs().RevokeAsync(default, default, default);
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(RoleNames.Admin, 2, true)]
    [Xunit.InlineData(RoleNames.Board, 2, false)]
    [Xunit.InlineData("", 1, false)]
    public async Task List_Viewer_RestrictsKeys(string role, int count, bool mayManageOther)
    {
        MakeEligible(_actor);
        MakeEligible(_owner);
        var mine = ExistingKey();
        mine.UserId = _actor;
        var theirs = ExistingKey();
        _repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([mine, theirs]);

        var rows = await _sut.ListAsync(Principal(_actor, role), Xunit.TestContext.Current.CancellationToken);

        rows.Should().HaveCount(count);
        rows.Single(r => r.Id == mine.Id).ViewerMayManage.Should().BeTrue();
        if (count > 1)
            rows.Single(r => r.Id == theirs.Id).ViewerMayManage.Should().Be(mayManageOther);
    }

    [HumansFact]
    public async Task GetOwnerCandidates_SuspendedAdmin_IsExcluded()
    {
        var suspended = Guid.NewGuid();
        var board = Guid.NewGuid();
        MakeEligible(_owner);
        MakeEligible(board, admin: false, board: true);
        MakeEligible(suspended, state: UserState.AdminSuspended);
        _roles.GetActiveUserIdsInRoleAsync(RoleNames.Admin, Arg.Any<CancellationToken>())
            .Returns([_owner, suspended]);
        _roles.GetActiveUserIdsInRoleAsync(RoleNames.Board, Arg.Any<CancellationToken>())
            .Returns([board, _owner]);

        var candidates = await _sut.GetOwnerCandidatesAsync(Xunit.TestContext.Current.CancellationToken);

        candidates.Should().BeEquivalentTo([_owner, board]);
    }

    [HumansFact]
    public async Task Issue_TasksManager_KeyExpires()
    {
        MakeEligible(_owner, admin: false, board: false);
        _permissions.GetOwnersAsync(_owner, TasksPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([new Owner("Team", Guid.NewGuid())]);
        BackdoorApiKey? stored = null;
        await _repository.AddAsync(Arg.Do<BackdoorApiKey>(k => stored = k), Arg.Any<CancellationToken>());

        var result = await _sut.CreateAsync(_owner, "tasks agent", Principal(_owner));

        result.Succeeded.Should().BeTrue();
        stored!.ExpiresAt.Should().Be(Now + BackdoorApiKeyService.ShortKeyLifetime);
        (await _sut.AdmitsAsync(_owner, BackdoorScope.AdminAndBoard)).Should().BeFalse();
    }

    private void MakeEligible(
        Guid userId, bool admin = true, bool board = false, UserState state = UserState.Active)
    {
        List<SystemRoleSnapshot> assignments = [];
        if (admin) assignments.Add(new SystemRoleSnapshot("Admin", null));
        if (board) assignments.Add(new SystemRoleSnapshot("Board", null));
        _roles.GetActiveForUserAsync(userId, Arg.Any<CancellationToken>()).Returns(assignments);
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = userId, State = state, PreferredLanguage = "en" },
                [], [], profile: null)));
    }

    [HumansFact]
    public async Task List_RefusedOwner_FlagsKey()
    {
        var suspended = Guid.NewGuid();
        MakeEligible(_owner);
        MakeEligible(suspended, state: UserState.AdminSuspended);
        var good = new BackdoorApiKey { Id = Guid.NewGuid(), UserId = _owner, Label = "a", KeyHash = "h1", DisplayPrefix = "hmn_a" };
        var stranded = new BackdoorApiKey { Id = Guid.NewGuid(), UserId = suspended, Label = "b", KeyHash = "h2", DisplayPrefix = "hmn_b" };
        _repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([good, stranded]);

        var rows = await _sut.ListAsync(Principal(_actor, RoleNames.Admin), Xunit.TestContext.Current.CancellationToken);

        rows.Single(r => r.Id == good.Id).IsOwnerEligible.Should().BeTrue();
        rows.Single(r => r.Id == stranded.Id).IsOwnerEligible.Should().BeFalse();
    }

    [HumansFact]
    public async Task ResolveOwner_NeverExpiringKeyRoleLost_Lapses()
    {
        MakeEligible(_owner, admin: false, board: false);
        var key = ExistingKey();
        key.CreatedAt = Now - BackdoorApiKeyService.ShortKeyLifetime;
        _repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([key]);

        var row = (await _sut.ListAsync(Principal(_actor, RoleNames.Admin), Xunit.TestContext.Current.CancellationToken)).Single();

        row.ExpiresAt.Should().Be(Now);
        row.IsExpired.Should().BeTrue();
    }

    [HumansFact]
    public async Task Create_ValidLabel_KeepsPlaintextOutOfStorage()
    {
        MakeEligible(_owner);
        BackdoorApiKey? stored = null;
        await _repository.AddAsync(Arg.Do<BackdoorApiKey>(k => stored = k), Arg.Any<CancellationToken>());

        var result = await _sut.CreateAsync(_owner, "triage agent", Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeTrue();
        result.PlaintextKey.Should().StartWith("hmn_");

        stored.Should().NotBeNull();
        stored!.KeyHash.Should().HaveLength(64).And.NotContain(result.PlaintextKey!);
        stored.DisplayPrefix.Should().Be(result.PlaintextKey![..12]);
        stored.UserId.Should().Be(_owner);
        stored.CreatedByUserId.Should().Be(_actor);
        stored.CreatedAt.Should().Be(Now);
        stored.IsActive.Should().BeTrue();
    }

    [HumansFact]
    public async Task Create_BoardMember_Succeeds()
    {
        MakeEligible(_owner, admin: false, board: true);

        var result = await _sut.CreateAsync(_owner, "board laptop", Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task Issue_BoardOwnKey_NeverExpires()
    {
        MakeEligible(_owner, admin: false, board: true);
        BackdoorApiKey? stored = null;
        await _repository.AddAsync(Arg.Do<BackdoorApiKey>(k => stored = k), Arg.Any<CancellationToken>());

        var result = await _sut.CreateAsync(_owner, "board laptop", Principal(_owner));

        result.Succeeded.Should().BeTrue();
        stored!.ExpiresAt.Should().BeNull();
    }

    [HumansFact]
    public async Task ResolveOwner_ExpiredKey_IsRefused()
    {
        MakeEligible(_owner);
        var key = ExistingKey();
        key.ExpiresAt = Now;
        _repository.FindActiveByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(key);

        (await _sut.ResolveOwnerAsync("hmn_whatever")).Should().BeNull();

        await _repository.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    [HumansFact]
    public async Task Create_NamelessMember_Refused()
    {
        MakeEligible(_owner, admin: false, board: false);

        var result = await _sut.CreateAsync(_owner, "triage agent", Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        result.PlaintextKey.Should().BeNull();
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [HumansFact]
    public async Task Create_NamedMember_Refused()
    {
        MakeNamedMember();

        var result = await _sut.CreateAsync(_owner, "my agent", Principal(_owner));

        result.Error.Should().Be(BackdoorKeyError.NotEligible);
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [HumansFact]
    public async Task MayConnect_NamedMember_True()
    {
        MakeNamedMember();

        (await _sut.MayConnectAsync(_owner)).Should().BeTrue();
    }

    private void MakeNamedMember()
    {
        _roles.GetActiveForUserAsync(_owner, Arg.Any<CancellationToken>()).Returns([]);
        _users.GetUserInfoAsync(_owner, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(
                new User { Id = _owner, State = UserState.Active, PreferredLanguage = "en", BurnerName = "Sparkle", FirstName = "Ana", LastName = "Ruiz" },
                [], [], UserFixtures.Profile())));
    }

    [HumansFact]
    public async Task Create_BlankLabel_Refused()
    {
        MakeEligible(_owner);

        var result = await _sut.CreateAsync(_owner, "  ", Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [HumansFact]
    public async Task Create_LabelTooLong_Refused()
    {
        MakeEligible(_owner);

        // The form caps this at 100, but the endpoint is reachable without the form and the
        // column is varchar(100) — an unvalidated label would be a 500 from the insert.
        var result = await _sut.CreateAsync(_owner, new string('x', 101), Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [HumansFact]
    public async Task Create_ValidKey_AuditsEntryNamingOwner()
    {
        MakeEligible(_owner);

        await _sut.CreateAsync(_owner, "triage agent", Principal(_actor, RoleNames.Admin));

        await _audit.Received(1).LogAsync(
            BackdoorAuditActions.BackdoorApiKeyCreated,
            BackdoorAuditSubjectTypes.BackdoorApiKey,
            Arg.Any<Guid>(),
            Arg.Is<string>(d => d.Contains("triage agent")),
            _actor,
            targetId: _owner,
            targetType: AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task Issue_Twice_ProducesDifferentKeys()
    {
        MakeEligible(_owner);

        var first = await _sut.CreateAsync(_owner, "one", Principal(_actor, RoleNames.Admin));
        var second = await _sut.CreateAsync(_owner, "two", Principal(_actor, RoleNames.Admin));

        first.PlaintextKey.Should().NotBe(second.PlaintextKey);
    }

    [HumansFact]
    public async Task Revoke_ActiveKey_IsAudited()
    {
        var key = ExistingKey();
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);
        _repository.RevokeAsync(key.Id, _actor, Now, Arg.Any<CancellationToken>()).Returns(true);

        (await _sut.RevokeAsync(key.Id, Principal(_actor, RoleNames.Admin))).Should().BeNull();

        await _audit.Received(1).LogAsync(
            BackdoorAuditActions.BackdoorApiKeyRevoked, BackdoorAuditSubjectTypes.BackdoorApiKey, key.Id,
            Arg.Any<string>(), _actor, key.UserId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task Revoke_AlreadyRevoked_IsNoOp()
    {
        var key = ExistingKey();
        key.RevokedAt = Now;
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);

        (await _sut.RevokeAsync(key.Id, Principal(_actor, RoleNames.Admin))).Should().Be(BackdoorKeyError.AlreadyRevoked);

        await _repository.DidNotReceiveWithAnyArgs().RevokeAsync(default, default, default);
    }

    [HumansFact]
    public async Task Rotate_ActiveKey_KeepsLabel()
    {
        var key = ExistingKey();
        MakeEligible(key.UserId);
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);
        _repository.RotateAsync(key.Id, _actor, Now, Arg.Any<BackdoorApiKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        BackdoorApiKey? replacement = null;
        _repository.RotateAsync(key.Id, _actor, Now, Arg.Do<BackdoorApiKey>(k => replacement = k), Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.RotateAsync(key.Id, Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeTrue();
        replacement.Should().NotBeNull();
        replacement!.Label.Should().Be(key.Label);
        replacement.UserId.Should().Be(key.UserId);
        replacement.KeyHash.Should().NotBe(key.KeyHash);
        await _repository.Received(1).RotateAsync(key.Id, _actor, Now, Arg.Any<BackdoorApiKey>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// The audit half of a rotate: two entries, revoke then create, both naming the actor and
    /// the owner. Without this, a rotate that silently skipped one of them would still pass.
    /// </summary>
    [HumansFact]
    public async Task Rotate_ActiveKey_AuditsRevokeThenCreate()
    {
        var key = ExistingKey();
        MakeEligible(key.UserId);
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);
        _repository.RotateAsync(key.Id, _actor, Now, Arg.Any<BackdoorApiKey>(), Arg.Any<CancellationToken>())
            .Returns(true);

        (await _sut.RotateAsync(key.Id, Principal(_actor, RoleNames.Admin))).Succeeded.Should().BeTrue();

        Received.InOrder(() =>
        {
            _ = _audit.LogAsync(
                BackdoorAuditActions.BackdoorApiKeyRevoked, BackdoorAuditSubjectTypes.BackdoorApiKey, key.Id,
                Arg.Any<string>(), _actor, key.UserId, AuditSubjectTypes.User);
            _ = _audit.LogAsync(
                BackdoorAuditActions.BackdoorApiKeyCreated, BackdoorAuditSubjectTypes.BackdoorApiKey, Arg.Any<Guid>(),
                Arg.Any<string>(), _actor, key.UserId, AuditSubjectTypes.User);
        });
    }

    [HumansFact]
    public async Task Rotate_OwnerLostBothRoles_IsRefused()
    {
        var key = ExistingKey();
        MakeEligible(key.UserId, admin: false, board: false);
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);

        var result = await _sut.RotateAsync(key.Id, Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().RotateAsync(default, default, default, default!);
    }

    [HumansFact]
    public async Task Rotate_SuspendedOwner_IsRefused()
    {
        var key = ExistingKey();
        MakeEligible(key.UserId, admin: true, state: UserState.Suspended);
        _repository.GetByIdAsync(key.Id, Arg.Any<CancellationToken>()).Returns(key);

        var result = await _sut.RotateAsync(key.Id, Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().RotateAsync(default, default, default, default!);
    }

    [HumansFact]
    public async Task ResolveOwner_ValidKey_StampsLastUsed()
    {
        MakeEligible(_owner);
        BackdoorApiKey? stored = null;
        await _repository.AddAsync(Arg.Do<BackdoorApiKey>(k => stored = k), Arg.Any<CancellationToken>());
        var plaintext = (await _sut.CreateAsync(_owner, "triage agent", Principal(_actor, RoleNames.Admin))).PlaintextKey!;

        _repository.FindActiveByHashAsync(stored!.KeyHash, Arg.Any<CancellationToken>()).Returns(stored);

        _roles.ClearReceivedCalls();
        var resolved = await _sut.ResolveOwnerAsync(plaintext);

        resolved!.UserId.Should().Be(_owner);
        resolved.Roles.Select(r => r.RoleName).Should().Equal("Admin");
        await _roles.Received(1).GetActiveForUserAsync(_owner, Arg.Any<CancellationToken>());
        await _roles.DidNotReceiveWithAnyArgs().IsUserAdminAsync(default);
        await _roles.DidNotReceiveWithAnyArgs().IsUserBoardMemberAsync(default);
        await _repository.Received(1).TouchAsync(stored.Id, Now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ResolveOwner_UnknownKey_ReturnsNull()
    {
        _repository.FindActiveByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackdoorApiKey?>(null));

        (await _sut.ResolveOwnerAsync("hmn_nope")).Should().BeNull();
    }

    [HumansFact]
    public async Task ResolveOwner_EmptyKey_ReturnsNull()
    {
        (await _sut.ResolveOwnerAsync(string.Empty)).Should().BeNull();

        await _repository.DidNotReceiveWithAnyArgs().FindActiveByHashAsync(default!);
    }

    [HumansFact]
    public async Task ResolveOwner_SuspendedOwner_IsRefused()
    {
        var key = ExistingKey();
        _repository.FindActiveByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(key);
        // Suspension moves users.State and leaves the Admin assignment standing, so the role
        // half of the predicate still says yes.
        MakeEligible(_owner, admin: true, state: UserState.AdminSuspended);

        (await _sut.ResolveOwnerAsync("hmn_whatever")).Should().BeNull();

        await _repository.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    [HumansFact]
    public async Task Create_SuspendedAdmin_Refused()
    {
        MakeEligible(_owner, admin: true, state: UserState.Suspended);

        var result = await _sut.CreateAsync(_owner, "triage agent", Principal(_actor, RoleNames.Admin));

        result.Succeeded.Should().BeFalse();
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [HumansFact]
    public async Task ResolveOwner_OwnerLostBothRoles_IsRefused()
    {
        var key = ExistingKey();
        _repository.FindActiveByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(key);
        MakeEligible(_owner, admin: false, board: false);

        (await _sut.ResolveOwnerAsync("hmn_whatever")).Should().BeNull();

        // Refused, not revoked — restoring the role restores the key.
        await _repository.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
        await _repository.DidNotReceiveWithAnyArgs().RevokeAsync(default, default, default);
    }

    [HumansFact]
    public async Task Export_OwnerKeys_OmitHash()
    {
        var key = ExistingKey();
        _repository.GetForUserAsync(_owner, Arg.Any<CancellationToken>()).Returns([key]);

        var slices = await _sut.ContributeForUserAsync(_owner, Xunit.TestContext.Current.CancellationToken);

        var slice = slices.Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(BackdoorApiKeyService.BackdoorApiKeys);
        System.Text.Json.JsonSerializer.Serialize(slice.Data)
            .Should().Contain("triage agent").And.NotContain(key.KeyHash);
    }

    [HumansFact]
    public async Task Export_NoKey_IsNull()
    {
        _repository.GetForUserAsync(_owner, Arg.Any<CancellationToken>()).Returns([]);

        var slices = await _sut.ContributeForUserAsync(_owner, Xunit.TestContext.Current.CancellationToken);

        slices.Should().ContainSingle().Which.Data.Should().BeNull();
    }

    [HumansFact]
    public void Erasure_BackdoorKeys_AreDeclaredErased()
    {
        _sut.ErasureDeclaration.Should().ContainKey(BackdoorApiKeyService.BackdoorApiKeys)
            .WhoseValue.Should().BeNull("a credential has no basis to outlive its owner");
    }

    [HumansFact]
    public async Task Erase_OwnerKeys_AreHardDeleted()
    {
        await _sut.EraseForUserAsync(_owner, Xunit.TestContext.Current.CancellationToken);

        await _repository.Received(1).EraseForUserAsync(_owner, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Merge_EliminatedAccountKeys_MoveToSurvivor()
    {
        var survivor = Guid.NewGuid();

        await _sut.ReassignAsync(_owner, survivor, _actor, Now, Xunit.TestContext.Current.CancellationToken);

        await _repository.Received(1).ReassignToUserAsync(_owner, survivor, Arg.Any<CancellationToken>());
    }

    private BackdoorApiKey ExistingKey() => new()
    {
        Id = Guid.NewGuid(),
        UserId = _owner,
        KeyHash = new string('a', 64),
        DisplayPrefix = "hmn_abcdefgh",
        Label = "triage agent",
        CreatedAt = Now - Duration.FromDays(30),
        CreatedByUserId = _actor,
    };
}
