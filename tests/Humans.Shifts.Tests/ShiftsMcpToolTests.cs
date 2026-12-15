using Humans.Auth.Contracts;
using Humans.Base.Constants;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Domain;
using Humans.Shifts.Mcp;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Shifts.Tests;

public sealed class ShiftsMcpToolTests
{
    private readonly Guid _actor = Guid.NewGuid();
    private readonly IShiftManagement _shifts = Substitute.For<IShiftManagement>();
    private readonly IBurnSettingsService _settings = Substitute.For<IBurnSettingsService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IShiftRowView _signups = Substitute.For<IShiftRowView>();
    private readonly TeamInfo _team = new(Guid.NewGuid(), "Gate", null, "gate", true, false,
        SystemTeamType.None, true, false, false, true, default, []);
    private readonly BurnSettingsInfo _burn = new(Guid.NewGuid(), "Burn", 2027, "Europe/Madrid", new(2027, 7, 5),
        -14, 6, 9, -14, -10, -7, -2, new Dictionary<int, int>(), null, null, false);
    private readonly RotaInfo _rota;
    private readonly ShiftInfo _slot;
    private readonly ShiftAdminSignup _signup;

    public ShiftsMcpToolTests()
    {
        _rota = new(Guid.NewGuid(), _burn.Id, _team.Id, "Entry", "Role", "Secret instructions", ShiftPriority.Important,
            SignupPolicy.RequireApproval, RotaPeriod.Event, false, []);
        _slot = new(Guid.NewGuid(), _rota.Id, "Keep", 0, new(8, 0), 4, 1, 3, true, false, false);
        _signup = new(Guid.NewGuid(), Guid.NewGuid(), null, SignupStatus.Confirmed, default);
        _teams.GetTeamBySlugAsync("gate").Returns(_team);
        _settings.GetActiveAsync().Returns(_burn);
        _shifts.GetRotasByDepartmentAsync(_team.Id, _burn.Id).Returns([new(_rota, [new(_slot, [_signup])])]);
        _users.GetUserInfoAsync(_actor).Returns(UserFixtures.MakeUserInfo(_actor) with { FirstName = "A", LastName = "B" });
        _signups.GetUserAsync(_actor).Returns(new ShiftUserView(null, null, [], []));
    }

    private RequestContext<CallToolRequestParams> Context() => new(
        Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" })
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _actor.ToString())], "test")),
    };

    private void Allow() => _permissions.HasAsync(ShiftsPermissions.Manage, TeamOwner.Of(_team.Id)).Returns(true);
    private ShiftManagerTool Write() => new(_shifts, _settings, _teams, _permissions, SystemClock.Instance);
    private ShiftsTool Read() => new(_shifts, _settings, _teams, _permissions,
        TestShiftsCaller.CreateReader(_actor, _users, _settings, _signups, _permissions, _roles));

    [HumansFact]
    public async Task Read_ClosedBrowsing_RefusesVolunteer()
    {
        var error = await Assert.ThrowsAsync<McpException>(() => Read().ReadAsync(Context(), rota: _rota.Id));
        error.Message.Should().Contain("closed");
        await _shifts.DidNotReceiveWithAnyArgs().GetBrowseShiftsAsync(default!);
    }

    [HumansFact]
    public async Task Read_Volunteer_OmitsRestrictedFields()
    {
        _settings.GetActiveAsync().Returns(_burn with { IsShiftBrowsingOpen = true });
        _shifts.GetBrowseShiftsAsync(new ShiftBrowseQuery(_burn.Id)).Returns([
            new(_slot with { AdminOnly = false }, _rota with { IsVisibleToVolunteers = true }, _team.Name,
                _burn.GateOpeningDate, default, default, default, 0, 1, 2, [])]);
        var json = JsonSerializer.Serialize(await Read().ReadAsync(Context(), shift: _slot.Id));
        json.Should().Contain("2027-07-05").And.Contain("08:00").And.NotContain("Secret instructions");
    }

    [HumansFact]
    public async Task Read_Approver_SeesPlanWithoutIdentities()
    {
        _permissions.HasAsync(ShiftsPermissions.Approve, TeamOwner.Of(_team.Id)).Returns(true);
        var json = JsonSerializer.Serialize(await Read().ReadAsync(Context(), "gate", _rota.Id));
        json.Should().Contain("Secret instructions").And.Contain(_slot.Id.ToString()).And.NotContain(_signup.UserId.ToString());
    }

    [HumansTheory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Board)]
    [InlineData(ShiftsRoles.ShiftsAdmin)]
    public async Task Read_ReaderRole_SeesPlanning(string role)
    {
        _roles.GetActiveForUserAsync(_actor).Returns([new SystemRoleSnapshot(role, null)]);

        var json = JsonSerializer.Serialize(await Read().ReadAsync(Context(), "gate", _rota.Id));

        json.Should().Contain("Secret instructions").And.NotContain(_signup.UserId.ToString());
    }

    [HumansFact]
    public async Task Read_ExistingSignup_BypassesClosedBrowsing()
    {
        _signups.GetUserAsync(_actor).Returns(new ShiftUserView(null, null, [], [new(_signup, _slot, _rota)]));
        _shifts.GetBrowseShiftsAsync(new ShiftBrowseQuery(_burn.Id)).Returns([
            new(_slot with { AdminOnly = false }, _rota with { IsVisibleToVolunteers = true }, _team.Name,
                _burn.GateOpeningDate, default, default, default, 0, 1, 2, [])]);

        var json = JsonSerializer.Serialize(await Read().ReadAsync(Context(), shift: _slot.Id));

        json.Should().Contain(_slot.Id.ToString()).And.NotContain("Secret instructions");
    }

    [HumansFact]
    public async Task Read_ManagerElsewhere_UsesRestrictedBrowse()
    {
        _permissions.GetOwnersAsync(ShiftsPermissions.Manage).Returns([TeamOwner.Of(Guid.NewGuid())]);
        _shifts.GetBrowseShiftsAsync(new ShiftBrowseQuery(_burn.Id,
            Flags: ShiftBrowseQueryFlags.IncludeAdminOnly | ShiftBrowseQueryFlags.IncludeHidden)).Returns([
            new(_slot, _rota, _team.Name, _burn.GateOpeningDate, default, default, default, 0, 1, 2, [])]);

        var json = JsonSerializer.Serialize(await Read().ReadAsync(Context(), shift: _slot.Id));

        json.Should().Contain(_slot.Id.ToString()).And.Contain("\"AdminOnly\":true").And.NotContain("Secret instructions");
    }

    [HumansFact]
    public async Task Read_NamelessVolunteer_RefusesBrowsing()
    {
        _users.GetUserInfoAsync(_actor).Returns(UserFixtures.MakeUserInfo(_actor) with { FirstName = "" });
        _settings.GetActiveAsync().Returns(_burn with { IsShiftBrowsingOpen = true });

        var error = await Assert.ThrowsAsync<McpException>(() => Read().ReadAsync(Context()));

        error.Message.Should().Contain("Complete your name");
        await _shifts.DidNotReceiveWithAnyArgs().GetBrowseShiftsAsync(default!);
    }

    [HumansFact]
    public async Task Manage_ApproverOnly_RefusesBeforeReadingPlan()
    {
        _permissions.HasAsync(ShiftsPermissions.Approve, TeamOwner.Of(_team.Id)).Returns(true);
        await Assert.ThrowsAsync<McpException>(() => Write().ManageAsync(Context(), ShiftManageAction.EditRota, "gate", _rota.Id, name: "New"));
        await _shifts.DidNotReceiveWithAnyArgs().GetRotasByDepartmentAsync(default, default);
    }

    [HumansFact]
    public async Task Manage_UnknownRota_RefusesEdit()
    {
        Allow();
        await Assert.ThrowsAsync<McpException>(() => Write().ManageAsync(Context(), ShiftManageAction.EditRota, "gate", Guid.NewGuid(), name: "New"));
        await _shifts.DidNotReceiveWithAnyArgs().UpdateRotaAsync(default!);
    }

    [HumansFact]
    public async Task Manage_ShiftOutsideRota_RefusesEdit()
    {
        Allow();
        await Assert.ThrowsAsync<McpException>(() => Write().ManageAsync(Context(), ShiftManageAction.EditShift, "gate", _rota.Id, Guid.NewGuid(), max: 4));
        await _shifts.DidNotReceiveWithAnyArgs().UpdateShiftAsync(default!);
    }

    [HumansFact]
    public async Task Manage_NewRota_CreatesHiddenDraft()
    {
        Allow();
        var tag = new ShiftTagSummary(Guid.NewGuid(), "Lifting");
        _shifts.GetTagsAsync().Returns([tag]);
        await Write().ManageAsync(Context(), ShiftManageAction.AddRota, "gate", name: "Water", tags: ["lifting"]);
        await _shifts.Received().CreateRotaAsync(Arg.Is<Rota>(r => r.TeamId == _team.Id && r.EventSettingsId == _burn.Id
            && r.Name == "Water" && !r.IsVisibleToVolunteers), Arg.Is<IReadOnlyList<Guid>>(ids => ids.Single() == tag.Id));
    }

    [HumansFact]
    public async Task Manage_DescriptionOnly_PreservesRotaSettings()
    {
        Allow();
        _shifts.UpdateRotaAsync(Arg.Any<UpdateRotaInput>()).Returns(true);
        await Write().ManageAsync(Context(), ShiftManageAction.EditRota, "gate", _rota.Id, description: "New");
        await _shifts.Received().UpdateRotaAsync(new(_rota.Id, _rota.Name, "New", _rota.PracticalInfo,
            _rota.Priority, _rota.Policy, _rota.Period, false, null));
    }

    [HumansFact]
    public async Task Manage_MaxOnly_PreservesSchedule()
    {
        Allow();
        _shifts.UpdateShiftAsync(Arg.Any<UpdateShiftInput>()).Returns(ShiftMutationResult.Success("Updated", _slot.Id));
        await Write().ManageAsync(Context(), ShiftManageAction.EditShift, "gate", _rota.Id, _slot.Id, max: 6);
        await _shifts.Received().UpdateShiftAsync(new(_slot.Id, _team.Id, "Keep", 0, _slot.StartTime, 4, 1, 6, true));
    }

    [HumansFact]
    public async Task Manage_NewShift_UsesEventLocalTime()
    {
        Allow();
        _shifts.CreateShiftAsync(Arg.Any<CreateShiftInput>()).Returns(ShiftMutationResult.Success("Created", Guid.NewGuid()));
        await Write().ManageAsync(Context(), ShiftManageAction.AddShift, "gate", _rota.Id,
            date: "2027-07-06", start: "16:30", hours: 2.5, min: 1, max: 3);
        await _shifts.Received().CreateShiftAsync(new(_rota.Id, _team.Id, null, 1, new(16, 30), 2.5, 1, 3, false, false));
    }

    [HumansFact]
    public async Task Manage_DuplicateEventSlot_RejectsWholeRange()
    {
        Allow();
        await Assert.ThrowsAsync<McpException>(() => Write().ManageAsync(Context(), ShiftManageAction.Generate, "gate", _rota.Id,
            date: "2027-07-05", end: "2027-07-10", start: "08:00", hours: 4, min: 1, max: 3));
        await _shifts.DidNotReceiveWithAnyArgs().GenerateEventShiftsAsync(default!);
    }

    [HumansFact]
    public async Task Manage_Preview_UsesPreviewGeneration()
    {
        Allow();
        _shifts.GenerateEventShiftsAsync(Arg.Any<GenerateEventShiftsInput>()).Returns(ShiftGenerationResult.Success("Would create 2"));
        await Write().ManageAsync(Context(), ShiftManageAction.Preview, "gate", _rota.Id,
            date: "2027-07-06", end: "2027-07-07", start: "08:00", hours: 4, min: 1, max: 3);
        await _shifts.Received().GenerateEventShiftsAsync(Arg.Is<GenerateEventShiftsInput>(i => i.Preview && i.StartDayOffset == 1 && i.EndDayOffset == 2));
    }
}
