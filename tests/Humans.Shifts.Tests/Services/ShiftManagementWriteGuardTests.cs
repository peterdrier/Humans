using Humans.Shifts.Domain;
using Humans.Auth.Contracts;
using Humans.Teams.Domain;
using AwesomeAssertions;
using Humans.Shifts.Services;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Base.Enums;
using Humans.Shifts.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NodaTime;
using NSubstitute;
using Xunit;
using Humans.Users.Contracts;
using Humans.Settings.Contracts;
using Humans.Permissions.Contracts;
using Humans.Base.Authorization;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftManagementWriteGuardTests : ShiftsTestHarness
{
    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 12, 0);

    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly ITeamService _teamService;
    private readonly ShiftManagementService _service;

    public ShiftManagementWriteGuardTests()
        : base(TestNow)
    {
        Caller.AsUser(Guid.NewGuid());
        _teamService = Substitute.For<ITeamService>();
        var roleAssignments = Substitute.For<ISystemRoleService>();
        var userService = Substitute.For<IUserService>();
        userService.StubGetUserInfosFromContext(Db);

        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyDictionary<Guid, TeamInfo>>(
                TeamsDb.Teams.AsEnumerable().ToDictionary(t => t.Id, ToTeamInfo)));
        _teamService.GetTeamAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var id = ci.Arg<Guid>();
                var team = TeamsDb.Teams.AsEnumerable().FirstOrDefault(t => t.Id == id);
                return Task.FromResult(team is null ? null : ToTeamInfo(team));
            });

        var serviceProvider = new ServiceLocatorBuilder()
            .With(_teamService)
            .With(userService)
            .With(userService)
            .With(roleAssignments)
            .Build();

        _service = new ShiftManagementService(
            new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock),
            AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            serviceProvider,
            NewCalendarResolver(),
            Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateRota_NoPermission_IsDenied(bool signedIn)
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Gate");
        await SaveAllAsync();
        if (!signedIn) Caller.AsNobody();

        await DenyPlanWriteAsync(() => _service.CreateRotaAsync(NewRota(es.Id, team.Id)));

        (await ShiftsDb.Rotas.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task UpdateRota_OtherTeamPermission_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        await DenyPlanWriteAsync(() => _service.UpdateRotaAsync(EditOf(rota, "Denied edit", null)));

        (await ShiftsDb.Rotas.AsNoTracking().SingleAsync()).Name.Should().Be(rota.Name);
    }

    [HumansFact]
    public async Task MoveRota_Coordinator_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();
        _permissions.HoldsAsync(Caller.UserId!.Value, ShiftsPermissions.Manage, TeamOwner.Of(rota.TeamId),
            Arg.Any<CancellationToken>()).Returns(true);

        await DenyPlanWriteAsync(() => _service.MoveRotaToTeamAsync(new(rota.Id, rota.TeamId, Guid.NewGuid())));

        (await ShiftsDb.Rotas.AsNoTracking().SingleAsync()).TeamId.Should().Be(rota.TeamId);
    }

    [HumansFact]
    public async Task CreateShift_OtherTeamPermission_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        await DenyPlanWriteAsync(() => _service.CreateShiftAsync(NewShiftInput(rota, 0)));

        (await ShiftsDb.Shifts.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task CreateShift_ManagerOnly_CreatesShift()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();
        CallerHoldsAll = false;
        _permissions.HoldsAsync(Caller.UserId!.Value, ShiftsPermissions.Manage, TeamOwner.Of(rota.TeamId),
            Arg.Any<CancellationToken>()).Returns(true);

        var result = await _service.CreateShiftAsync(NewShiftInput(rota, 0));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task UpdateShift_OtherTeamPermission_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, 0);
        await SaveAllAsync();

        await DenyPlanWriteAsync(() => _service.UpdateShiftAsync(NewUpdateInput(shift, rota.TeamId, 1)));

        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(0);
    }

    [HumansFact]
    public async Task GenerateEventShifts_OtherTeamPermission_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        await DenyPlanWriteAsync(() => _service.GenerateEventShiftsAsync(new(rota.Id, rota.TeamId, 0, 1,
            [new(new LocalTime(8, 0), 4)], 1, 3)));

        (await ShiftsDb.Shifts.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_OtherTeamPermission_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        await DenyPlanWriteAsync(() => _service.CreateBuildStrikeShiftsAsync(new(rota.Id, rota.TeamId, [new(-3, 1, 3)])));

        (await ShiftsDb.Shifts.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task Seeding_NoCaller_CreatesPlan()
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Gate");
        await SaveAllAsync();
        Caller.AsNobody();
        var seeding = (IShiftSeeding)_service;
        var rotaId = Guid.NewGuid();

        (await seeding.CreateRotaAsync(new(team.Id, es.Id, "Demo", ShiftPriority.Normal,
            SignupPolicy.RequireApproval, RotaPeriod.Event, true, rotaId))).Should().Be(rotaId);
        var rota = await ShiftsDb.Rotas.AsNoTracking().SingleAsync();
        (await seeding.CreateShiftAsync(NewShiftInput(rota, 0))).Succeeded.Should().BeTrue();

        (await ShiftsDb.Shifts.CountAsync()).Should().Be(1);
    }

    private async Task DenyPlanWriteAsync(Func<Task> write)
    {
        CallerHoldsAll = false;
        if (Caller.UserId is { } id)
            _permissions.HoldsAsync(id, ShiftsPermissions.Manage, TeamOwner.Of(Guid.NewGuid()),
                Arg.Any<CancellationToken>()).Returns(true);

        await write.Should().ThrowAsync<AccessDeniedException>();

        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRota_Saved_RecordsPlanChange()
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Gate");
        await SaveAllAsync();
        var rota = NewRota(es.Id, team.Id);

        await _service.CreateRotaAsync(rota);

        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), rota.Id,
            Arg.Is<string>(text => text.Contains("Created rota", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task UpdateRota_Saved_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        (await _service.UpdateRotaAsync(EditOf(rota, "Renamed", null))).Should().BeTrue();

        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), rota.Id,
            Arg.Is<string>(text => text.Contains("Updated rota", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task CreateShift_Saved_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(NewShiftInput(rota, 0));

        result.Succeeded.Should().BeTrue();
        var saved = await ShiftsDb.Shifts.AsNoTracking().SingleAsync();
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Shift), saved.Id,
            Arg.Is<string>(text => text.Contains("Created shift", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task UpdateShift_Saved_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, 0);
        await SaveAllAsync();

        (await _service.UpdateShiftAsync(NewUpdateInput(shift, rota.TeamId, 1))).Succeeded.Should().BeTrue();

        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Shift), shift.Id,
            Arg.Is<string>(text => text.Contains("Updated shift", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task GenerateEventShifts_Saved_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new(rota.Id, rota.TeamId, 0, 1,
            [new(new LocalTime(8, 0), 4)], 1, 3));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.CountAsync()).Should().Be(2);
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), rota.Id,
            Arg.Is<string>(text => text.Contains("Generated 2 shifts", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_Saved_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(new(rota.Id, rota.TeamId, [new(-3, 1, 3), new(-2, 1, 3)]));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.CountAsync()).Should().Be(2);
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), rota.Id,
            Arg.Is<string>(text => text.Contains("Created 2 all-day shifts", StringComparison.Ordinal)));
    }

    [HumansFact]
    public async Task DeleteRota_Empty_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();
        var actor = Guid.NewGuid();

        (await _service.As(Caller, actor).DeleteRotaAsync(rota.Id)).ErrorKey.Should().BeNull();

        ShiftsDb.Rotas.Should().BeEmpty();
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), rota.Id,
            Arg.Is<string>(text => text.Contains("Deleted rota", StringComparison.Ordinal)), actor);
    }

    [HumansFact]
    public async Task DeleteShift_Empty_RecordsPlanChange()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, 0);
        await SaveAllAsync();
        var actor = Guid.NewGuid();

        (await _service.As(Caller, actor).DeleteShiftAsync(shift.Id)).ErrorKey.Should().BeNull();

        ShiftsDb.Shifts.Should().BeEmpty();
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Shift), shift.Id,
            Arg.Is<string>(text => text.Contains("Deleted shift", StringComparison.Ordinal)), actor);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetVolunteerTagPreferences_ValidSelection_ReplacesOrClears(bool clear)
    {
        var userId = Guid.NewGuid();
        var oldTag = new ShiftTag { Id = Guid.NewGuid(), Name = "Old" };
        var newTag = new ShiftTag { Id = Guid.NewGuid(), Name = "New" };
        ShiftsDb.ShiftTags.AddRange(oldTag, newTag);
        ShiftsDb.VolunteerTagPreferences.Add(new VolunteerTagPreference
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftTagId = oldTag.Id,
        });
        await ShiftsDb.SaveChangesAsync();

        (await _service.SetVolunteerTagPreferencesAsync(userId,
            clear ? [] : [newTag.Id, newTag.Id])).Should().BeTrue();

        var saved = await ShiftsDb.VolunteerTagPreferences.AsNoTracking()
            .Where(p => p.UserId == userId).Select(p => p.ShiftTagId)
            .ToListAsync();
        saved.Should().Equal(clear ? [] : [newTag.Id]);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetVolunteerTagPreferences_UnknownTag_PreservesExistingSelection(bool emptyId)
    {
        var userId = Guid.NewGuid();
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "Existing" };
        ShiftsDb.ShiftTags.Add(tag);
        ShiftsDb.VolunteerTagPreferences.Add(new VolunteerTagPreference
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftTagId = tag.Id,
        });
        await ShiftsDb.SaveChangesAsync();

        (await _service.SetVolunteerTagPreferencesAsync(userId,
            [tag.Id, emptyId ? Guid.Empty : Guid.NewGuid()])).Should().BeFalse();

        var saved = await ShiftsDb.VolunteerTagPreferences.AsNoTracking()
            .Where(p => p.UserId == userId).Select(p => p.ShiftTagId)
            .ToListAsync();
        saved.Should().Equal(tag.Id);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanApproveSignups_IsShiftsApproveOnTheTeam(bool holds)
    {
        using var cancellation = new CancellationTokenSource();
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _permissions.HoldsAsync(userId, ShiftsPermissions.Approve, new Owner(TeamOwner.Kind, teamId), cancellation.Token)
            .Returns(holds);

        Caller.AsUser(userId);
        CallerHoldsAll = false;

        (await _service.CanApproveSignupsAsync(teamId, cancellation.Token)).Should().Be(holds);
    }

    [HumansFact]
    public async Task CreateRotaAsync_Throws_WhenTeamNotFound()
    {
        var es = SeedEventSettings();
        await SaveAllAsync();

        var act = () => _service.CreateRotaAsync(NewRota(es.Id, Guid.NewGuid()));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Team not found.");
        ShiftsDb.Rotas.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRotaAsync_Throws_WhenTeamIsSystemTeam()
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Volunteers", systemTeamType: SystemTeamType.Volunteers);
        await SaveAllAsync();

        var act = () => _service.CreateRotaAsync(NewRota(es.Id, team.Id));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Rotas cannot be created on system teams.");
        ShiftsDb.Rotas.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRotaAsync_Throws_WhenEventSettingsMissing()
    {
        var team = SeedDepartment("Gate");
        await SaveAllAsync();

        var act = () => _service.CreateRotaAsync(NewRota(Guid.NewGuid(), team.Id));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Event not found.");
        ShiftsDb.Rotas.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRotaAsync_Succeeds_ForAnInactiveCycle()
    {
        // "Active" is Settings' concept: a rota can be created against any real cycle, active or not.
        var es = SeedEventSettings(isActive: false);
        var team = SeedDepartment("Gate");
        await SaveAllAsync();

        await _service.CreateRotaAsync(NewRota(es.Id, team.Id));

        ShiftsDb.Rotas.Should().ContainSingle();
    }

    [HumansFact]
    public async Task CreateRotaAsync_NoKnobsRow_CreatesOne()
    {
        // The calendar (Settings) knows about the event, but Shifts has never
        // created its own knobs row for it — the first rota creates one.
        var eventId = Guid.NewGuid();
        var settingsService = Substitute.For<ISettingsService>();
        settingsService.GetEventSettingsByIdAsync(eventId, Arg.Any<CancellationToken>())
            .Returns(new EventSettingsInfo(
                Id: eventId, EventName: "Nowhere 2026", Year: 2026, TimeZoneId: "Europe/Madrid",
                GateOpeningDate: new LocalDate(2026, 7, 1), BuildStartOffset: -14, EventEndOffset: 6,
                StrikeEndOffset: 9,
                EarlyEntryCapacity: new Dictionary<int, int>(), BarriosEarlyEntryAllocation: null,
                EarlyEntryClose: null));
        var team = SeedDepartment("Gate");
        await SaveAllAsync();
        ShiftsDb.EventSettings.Should().BeEmpty("Shifts has no local knobs row for this event yet");

        var service = new ShiftManagementService(
            new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock),
            AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            new ServiceLocatorBuilder().With(_teamService).Build(),
            new EventCalendarResolver(settingsService, Substitute.For<IShiftManagementRepository>()), Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);

        await service.CreateRotaAsync(NewRota(eventId, team.Id));

        ShiftsDb.ChangeTracker.Clear();
        (await ShiftsDb.EventSettings.AsNoTracking().SingleAsync(e => e.Id == eventId))
            .Should().NotBeNull();
    }

    [HumansFact]
    public async Task CreateRotaAsync_Tags_SavedWithRota()
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Gate");
        var tag = SeedTag("Heavy lifting");
        await SaveAllAsync();

        var rota = NewRota(es.Id, team.Id);
        await _service.CreateRotaAsync(rota, [tag.Id]);

        var saved = await ShiftsDb.Rotas.AsNoTracking().Include(r => r.Tags)
            .SingleAsync(r => r.Id == rota.Id);
        saved.TeamId.Should().Be(team.Id);
        saved.UpdatedAt.Should().Be(TestNow);
        saved.Tags.Select(t => t.Id).Should().BeEquivalentTo([tag.Id]);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotaTagSaveFailure_DoesNotPersistRotaFields(bool create)
    {
        var (es, existing, _) = SeedRotaScenario(RotaPeriod.Event);
        var tag = SeedTag("Heavy lifting");
        await SaveAllAsync();
        var rota = create ? NewRota(es.Id, existing.TeamId) : existing;
        var originalName = rota.Name;
        var options = new DbContextOptionsBuilder<ShiftsDbContext>(
                (DbContextOptions<ShiftsDbContext>)ShiftsDb.GetService<IDbContextOptions>())
            .AddInterceptors(new FailRotaTagSave())
            .Options;
        var service = new ShiftManagementService(
            new ShiftRepository(new TestDbContextFactory<ShiftsDbContext>(options), ShiftsDb, Clock),
            AuditLog, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), new ServiceLocatorBuilder().With(_teamService).Build(),
            NewCalendarResolver(), Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);

        Func<Task> write = () => create
            ? service.CreateRotaAsync(rota, [tag.Id])
            : service.UpdateRotaAsync(EditOf(rota, "Renamed", [tag.Id]));

        await write.Should().ThrowAsync<IOException>();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!);
        await using var db = await ShiftsDbFactory.CreateDbContextAsync();
        var saved = await db.Rotas.AsNoTracking().Include(r => r.Tags).SingleOrDefaultAsync(r => r.Id == rota.Id);
        if (create) saved.Should().BeNull();
        else
        {
            saved!.Name.Should().Be(originalName);
            saved.Tags.Should().BeEmpty();
        }
    }

    private sealed class FailRotaTagSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries().Any(e =>
                string.Equals(e.Metadata.GetTableName(), "shift_rota_tags", StringComparison.Ordinal)
                && e.State is EntityState.Added or EntityState.Deleted))
                throw new IOException("Rota tag persistence failed.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [HumansFact]
    public async Task CreateRotaAsync_WithEmptyTagList_LeavesRotaUntagged()
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Gate");
        SeedTag("Heavy lifting");
        await SaveAllAsync();

        var rota = NewRota(es.Id, team.Id);
        await _service.CreateRotaAsync(rota, []);

        var saved = await ShiftsDb.Rotas.AsNoTracking().Include(r => r.Tags)
            .SingleAsync(r => r.Id == rota.Id);
        saved.Tags.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateRotaAsync_WithNullTagIds_LeavesExistingTags()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var tag = SeedTag("Heavy lifting");
        await SaveAllAsync();
        await _service.UpdateRotaAsync(EditOf(rota, rota.Name, [tag.Id]));

        await _service.UpdateRotaAsync(EditOf(rota, "Renamed", tagIds: null));

        var saved = await ShiftsDb.Rotas.AsNoTracking().Include(r => r.Tags)
            .SingleAsync(r => r.Id == rota.Id);
        saved.Name.Should().Be("Renamed");
        saved.Tags.Select(t => t.Id).Should().BeEquivalentTo([tag.Id]);
    }

    [HumansFact]
    public async Task UpdateRotaAsync_WithEmptyTagIds_ClearsExistingTags()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var tag = SeedTag("Heavy lifting");
        await SaveAllAsync();
        await _service.UpdateRotaAsync(EditOf(rota, rota.Name, [tag.Id]));

        await _service.UpdateRotaAsync(EditOf(rota, rota.Name, []));

        var saved = await ShiftsDb.Rotas.AsNoTracking().Include(r => r.Tags)
            .SingleAsync(r => r.Id == rota.Id);
        saved.Tags.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateRotaAsync_MissingRota_ReturnsFalse()
    {
        var updated = await _service.UpdateRotaAsync(EditOf(new Rota { Id = Guid.NewGuid(), Name = "Gone" }, "Gone", tagIds: null));

        updated.Should().BeFalse();
    }

    private static UpdateRotaInput EditOf(Rota rota, string name, IReadOnlyList<Guid>? tagIds) => new(
        rota.Id, name, rota.Description, rota.PracticalInfo, rota.Priority, rota.Policy,
        rota.Period, rota.IsVisibleToVolunteers, tagIds);

    [HumansFact]
    public async Task MoveRotaToTeamAsync_Fails_WhenRotaMissing()
    {
        var target = SeedDepartment("Target");
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(Guid.NewGuid(), Guid.NewGuid(), target.Id));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rota not found.");
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_WrongSourceTeam_Fails()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var target = SeedDepartment("Target");
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, Guid.NewGuid(), target.Id));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rota not found.");
        (await ShiftsDb.Rotas.AsNoTracking().SingleAsync(r => r.Id == rota.Id))
            .TeamId.Should().Be(rota.TeamId);
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_Fails_WhenTargetTeamMissing()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, rota.TeamId, Guid.NewGuid()));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Target team not found.");
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_TargetIsSubteam_Fails()
    {
        var (_, rota, department) = SeedRotaScenario(RotaPeriod.Event);
        var subTeam = SeedDepartment("Sub", parentTeamId: department.Id);
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, rota.TeamId, subTeam.Id));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rotas can only be moved to parent teams (departments).");
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_TargetIsSystemTeam_Fails()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var systemTeam = SeedDepartment("Volunteers", systemTeamType: SystemTeamType.Volunteers);
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, rota.TeamId, systemTeam.Id));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rotas cannot be moved to system teams.");
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_AlreadyOnTarget_Fails()
    {
        var (_, rota, department) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, rota.TeamId, department.Id));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rota is already in this team.");
        await AuditLog.DidNotReceive().LogAsync(
            ShiftsAuditActions.RotaMovedToTeam, Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_RepointsRota()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var target = SeedDepartment("Target");
        await SaveAllAsync();

        var result = await _service.MoveRotaToTeamAsync(
            new MoveRotaInput(rota.Id, rota.TeamId, target.Id));

        result.Succeeded.Should().BeTrue();
        result.RedirectSlug.Should().Be(target.Slug);
        ShiftsDb.ChangeTracker.Clear();
        var moved = await ShiftsDb.Rotas.AsNoTracking().SingleAsync(r => r.Id == rota.Id);
        moved.TeamId.Should().Be(target.Id);
        moved.UpdatedAt.Should().Be(TestNow);
    }

    [HumansFact]
    public async Task DeleteShiftAsync_Refuses_WhenShiftMissing()
    {
        var result = await _service.As(Caller, Guid.NewGuid()).DeleteShiftAsync(Guid.NewGuid());
        result.ErrorKey.Should().Be("Shifts_Signup_ShiftNotFound");
    }

    [HumansFact]
    public async Task DeleteShiftAsync_Refuses_WhenAnySignupIsConfirmed()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        SeedSignup(shift, SeedUser("Alice").Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).DeleteShiftAsync(shift.Id);
        result.ErrorKey.Should().Be("Shifts_Delete_ConfirmedSignups");
        result.ConfirmedSignups.Should().Be(1);
        (await ShiftsDb.Shifts.AsNoTracking().AnyAsync(s => s.Id == shift.Id)).Should().BeTrue();
    }

    [HumansFact]
    public async Task DeleteShiftAsync_NotManager_IsDenied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        await SaveAllAsync();
        CallerHoldsAll = false;

        var act = () => _service.As(Caller, Guid.NewGuid()).DeleteShiftAsync(shift.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.Shifts.AsNoTracking().AnyAsync(s => s.Id == shift.Id)).Should().BeTrue();
    }

    [HumansFact]
    public async Task DeleteShiftAsync_PendingSignups_DeletedWithShift()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var alice = SeedUser("Alice");
        var bob = SeedUser("Bob");
        SeedSignup(shift, alice.Id, SignupStatus.Pending);
        SeedSignup(shift, bob.Id, SignupStatus.Bailed);
        var pending = ShiftsDb.ShiftSignups.Local.Single(s => s.UserId == alice.Id);
        await SaveAllAsync();

        var actorUserId = Guid.NewGuid();
        await _service.As(Caller, actorUserId).DeleteShiftAsync(shift.Id);

        ShiftsDb.ChangeTracker.Clear();
        (await ShiftsDb.Shifts.AsNoTracking().AnyAsync(s => s.Id == shift.Id)).Should().BeFalse();
        (await ShiftsDb.ShiftSignups.AsNoTracking().AnyAsync(s => s.ShiftId == shift.Id)).Should().BeFalse();
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftSignupCancelled, nameof(ShiftSignup), pending.Id,
            Arg.Is<string>(text => text.Contains(rota.Name, StringComparison.Ordinal)
                && text.Contains("deleted", StringComparison.Ordinal)),
            actorUserId, alice.Id, "User");
        AuditLog.ReceivedCalls().Where(call => Equals(call.GetArguments()[0], ShiftsAuditActions.ShiftSignupCancelled))
            .Should().ContainSingle();
    }

    [HumansTheory]
    [InlineData(RotaPeriod.Build)]
    [InlineData(RotaPeriod.Event)]
    public async Task Generate_Preview_LeavesScheduleUnchanged(RotaPeriod period)
    {
        var (_, rota, _) = SeedRotaScenario(period);
        await SaveAllAsync();

        var preview = period == RotaPeriod.Event
            ? await _service.GenerateEventShiftsAsync(new(rota.Id, rota.TeamId, 0, 1, [new(new LocalTime(8, 0), 4)], 1, 3, Preview: true))
            : await _service.CreateBuildStrikeShiftsAsync(new(rota.Id, rota.TeamId, [new(-3, 1, 3), new(-2, 1, 3)], Preview: true));

        preview.Succeeded.Should().BeTrue();
        preview.Message.Should().Contain("Would create 2");
        ShiftsDb.Shifts.Should().BeEmpty();
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!);
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_OtherTeamsRota_Fails()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, Guid.NewGuid(), [new DayStaffingInput(-3, 1, 2)]));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Rota not found.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_Fails_WhenNoStaffingDaysSupplied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, []));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("At least one staffing day is required.");
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_MinAboveMax_Fails()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId,
            [
                new DayStaffingInput(-3, 1, 2),
                new DayStaffingInput(-2, 5, 4),
            ]));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("MinVolunteers cannot exceed MaxVolunteers.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_Succeeds_WhenMinEqualsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, [new DayStaffingInput(-3, 4, 4)]));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.CountAsync(s => s.RotaId == rota.Id)).Should().Be(1);
    }

    [HumansTheory]
    [InlineData(-15)]
    [InlineData(0)]
    public async Task CreateBuildStrikeShifts_BuildDayOutsideWindow_IsRefused(int dayOffset)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, [new DayStaffingInput(dayOffset, 1, 2)]));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("outside the build period");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(-14)]
    [InlineData(-1)]
    public async Task CreateBuildStrikeShifts_Accepts_BuildWindowEdges(int dayOffset)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, [new DayStaffingInput(dayOffset, 1, 2)]));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(dayOffset);
    }

    [HumansTheory]
    [InlineData(6)]
    [InlineData(10)]
    public async Task CreateBuildStrikeShifts_StrikeDayOutsideWindow_IsRefused(int dayOffset)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Strike);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, [new DayStaffingInput(dayOffset, 1, 2)]));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("outside the strike period");
    }

    [HumansTheory]
    [InlineData(7)]
    [InlineData(9)]
    public async Task CreateBuildStrikeShifts_Accepts_StrikeWindowEdges(int dayOffset)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Strike);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, [new DayStaffingInput(dayOffset, 1, 2)]));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(dayOffset);
    }

    [HumansTheory]
    [InlineData(-15, false)]
    [InlineData(10, false)]
    [InlineData(-14, true)]
    [InlineData(0, true)]
    [InlineData(9, true)]
    public async Task AllPeriodStaffing_Shifts_StayInEventWindow(int dayOffset, bool valid)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.All);
        await SaveAllAsync();
        var days = valid
            ? new List<DayStaffingInput> { new(dayOffset, 1, 2) }
            : new List<DayStaffingInput> { new(0, 1, 2), new(dayOffset, 1, 2) };
        var input = new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId, days);

        if (valid)
        {
            var result = await _service.CreateBuildStrikeShiftsAsync(input);
            result.Succeeded.Should().BeTrue();
            var saved = await ShiftsDb.Shifts.AsNoTracking().SingleAsync();
            saved.DayOffset.Should().Be(dayOffset);
            saved.IsAllDay.Should().BeTrue();
        }
        else
        {
            var result = await _service.CreateBuildStrikeShiftsAsync(input);
            ShiftsDb.Shifts.Should().BeEmpty();
            result.Succeeded.Should().BeFalse();
            result.Message.Should().Contain("outside the all period");
        }
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_NoNewDays_DoesNotAudit()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        SeedShift(rota, -3);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(new(rota.Id, rota.TeamId, [new(-3, 1, 3)]));

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("Created 0");
        (await ShiftsDb.Shifts.CountAsync()).Should().Be(1);
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!);
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_DaysWithShifts_AreSkipped()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        var existing = SeedShift(rota, dayOffset: -3);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId,
            [
                new DayStaffingInput(-3, 9, 9),
                new DayStaffingInput(-2, 1, 2),
            ]));

        result.Succeeded.Should().BeTrue();
        ShiftsDb.ChangeTracker.Clear();
        var shifts = await ShiftsDb.Shifts.AsNoTracking().OrderBy(s => s.DayOffset).ToListAsync();
        shifts.Select(s => s.DayOffset).Should().Equal(-3, -2);
        shifts.Single(s => s.DayOffset == -3).MaxVolunteers.Should().Be(existing.MaxVolunteers);
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_DayListedTwice_LastWins()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateBuildStrikeShiftsAsync(
            new ConfigureBuildStrikeStaffingInput(rota.Id, rota.TeamId,
            [
                new DayStaffingInput(-3, 1, 2),
                new DayStaffingInput(-3, 7, 8),
            ]));

        result.Succeeded.Should().BeTrue();
        var shift = await ShiftsDb.Shifts.AsNoTracking().SingleAsync();
        shift.MinVolunteers.Should().Be(7);
        shift.MaxVolunteers.Should().Be(8);
    }

    [HumansTheory]
    [InlineData(-1, 3)]
    [InlineData(0, 7)]
    [InlineData(4, 2)]
    public async Task GenerateEventShifts_RangeOutsideEvent_Fails(int start, int end)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id, rota.TeamId, start, end, [new ShiftTimeSlotInput(new LocalTime(8, 0), 4)], 1, 2));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Shift dates must fall within the event period.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GenerateEventShifts_LastEventDay_IsAccepted()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id, rota.TeamId, 6, 6, [new ShiftTimeSlotInput(new LocalTime(8, 0), 4)], 1, 2));

        result.Succeeded.Should().BeTrue();
        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(6);
    }

    [HumansFact]
    public async Task GenerateEventShifts_Fails_WhenNoTimeSlotsSupplied()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id, rota.TeamId, 0, 1, [], 1, 2));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("At least one time slot is required.");
    }

    [HumansFact]
    public async Task GenerateEventShifts_Fails_WhenMinExceedsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id, rota.TeamId, 0, 1, [new ShiftTimeSlotInput(new LocalTime(8, 0), 4)], 3, 2));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("MinVolunteers cannot exceed MaxVolunteers.");
    }

    [HumansFact]
    public async Task GenerateEventShifts_Succeeds_WhenMinEqualsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id, rota.TeamId, 0, 0, [new ShiftTimeSlotInput(new LocalTime(8, 0), 4)], 2, 2));

        result.Succeeded.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData("create", -1, 2)]
    [InlineData("update", -2, -1)]
    [InlineData("event", 0, 0)]
    [InlineData("build", -1, 2)]
    public async Task ShiftWrites_RejectInvalidStaffingWithoutChangingRows(string action, int minimum, int maximum)
    {
        var (_, rota, _) = SeedRotaScenario(string.Equals(action, "build", StringComparison.Ordinal) ? RotaPeriod.Build : RotaPeriod.Event);
        var original = string.Equals(action, "update", StringComparison.Ordinal) ? SeedShift(rota, 0) : null;
        await SaveAllAsync();

        var succeeded = action switch
        {
            "create" => (await _service.CreateShiftAsync(NewShiftInput(rota, 0) with
            { MinVolunteers = minimum, MaxVolunteers = maximum, })).Succeeded,
            "update" => (await _service.UpdateShiftAsync(NewUpdateInput(original!, rota.TeamId, 0) with
            { MinVolunteers = minimum, MaxVolunteers = maximum, })).Succeeded,
            "event" => (await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
                rota.Id, rota.TeamId, 0, 0, [new ShiftTimeSlotInput(new LocalTime(8, 0), 4)], minimum, maximum))).Succeeded,
            _ => (await _service.CreateBuildStrikeShiftsAsync(new ConfigureBuildStrikeStaffingInput(
                rota.Id, rota.TeamId, [new DayStaffingInput(-3, minimum, maximum)]))).Succeeded,
        };

        succeeded.Should().BeFalse();
        ShiftsDb.ChangeTracker.Clear();
        var rows = await ShiftsDb.Shifts.ToListAsync();
        if (original is null) rows.Should().BeEmpty();
        else
        {
            var unchanged = rows.Should().ContainSingle().Subject;
            unchanged.MinVolunteers.Should().Be(2);
            unchanged.MaxVolunteers.Should().Be(5);
        }
    }

    [HumansTheory]
    [InlineData("create", 0d)]
    [InlineData("update", -1d)]
    [InlineData("event", double.NaN)]
    [InlineData("create", double.PositiveInfinity)]
    [InlineData("create", double.MaxValue)]
    [InlineData("update", double.MaxValue)]
    [InlineData("event", double.MaxValue)]
    [InlineData("create", double.Epsilon)]
    [InlineData("update", double.Epsilon)]
    [InlineData("event", double.Epsilon)]
    [InlineData("create", 0.0003d)]
    [InlineData("update", 0.0003d)]
    [InlineData("event", 0.0003d)]
    public async Task TimedShiftWrites_RejectInvalidDurationWithoutChangingRows(string action, double hours)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var original = string.Equals(action, "update", StringComparison.Ordinal) ? SeedShift(rota, 0) : null;
        await SaveAllAsync();

        var succeeded = action switch
        {
            "create" => (await _service.CreateShiftAsync(NewShiftInput(rota, 0) with { DurationHours = hours })).Succeeded,
            "update" => (await _service.UpdateShiftAsync(NewUpdateInput(original!, rota.TeamId, 0) with
            { DurationHours = hours, Description = "Attempted invalid edit", })).Succeeded,
            _ => (await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(rota.Id, rota.TeamId, 0, 0,
                [new ShiftTimeSlotInput(new LocalTime(8, 0), 4), new ShiftTimeSlotInput(new LocalTime(14, 0), hours)], 1, 2))).Succeeded,
        };

        succeeded.Should().BeFalse();
        ShiftsDb.ChangeTracker.Clear();
        var rows = await ShiftsDb.Shifts.ToListAsync();
        if (original is null) rows.Should().BeEmpty();
        else
        {
            var unchanged = rows.Should().ContainSingle().Subject;
            unchanged.Duration.Should().Be(Duration.FromHours(4));
            unchanged.Description.Should().Be(original.Description);
        }
    }

    [HumansTheory]
    [InlineData("create", false, 100_000_000d, false)]
    [InlineData("update", false, 100_000_000d, false)]
    [InlineData("event", false, 100_000_000d, false)]
    [InlineData("create", false, 72d, true)]
    [InlineData("update", false, 72d, true)]
    [InlineData("event", false, 72d, true)]
    [InlineData("create", true, 40d, false)]
    [InlineData("update", true, 40d, false)]
    [InlineData("event", true, 40d, false)]
    [InlineData("create", true, 39d, true)]
    [InlineData("update", true, 39d, true)]
    [InlineData("event", true, 39d, true)]
    public async Task ShiftWrites_Ends_StayWithinCalendar(
        string action, bool nearCalendarEnd, double hours, bool expectedSuccess)
    {
        var (es, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        var calendar = Calendars[es.Id];
        if (nearCalendarEnd)
        {
            calendar.GateOpeningDate = new LocalDate(9999, 12, 30);
            calendar.EventEndOffset = 0;
            calendar.StrikeEndOffset = 0;
        }
        var original = string.Equals(action, "update", StringComparison.Ordinal) ? SeedShift(rota, 0) : null;
        var originalDescription = original?.Description;
        await SaveAllAsync();

        var succeeded = action switch
        {
            "create" => (await _service.CreateShiftAsync(NewShiftInput(rota, 0) with { DurationHours = hours })).Succeeded,
            "update" => (await _service.UpdateShiftAsync(NewUpdateInput(original!, rota.TeamId, 0) with
            { DurationHours = hours, Description = "Changed schedule", })).Succeeded,
            _ => (await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(rota.Id, rota.TeamId, 0, 0,
                [new ShiftTimeSlotInput(new LocalTime(8, 0), 4), new ShiftTimeSlotInput(new LocalTime(8, 0), hours)], 1, 2))).Succeeded,
        };

        succeeded.Should().Be(expectedSuccess);
        ShiftsDb.ChangeTracker.Clear();
        var rows = await ShiftsDb.Shifts.ToListAsync();
        if (expectedSuccess)
        {
            rows.Should().Contain(row => row.Duration == Duration.FromHours(hours));
            var resolvedCalendar = await NewCalendarResolver().GetByIdAsync(calendar.Id);
            foreach (var row in rows)
            {
                var end = row.GetAbsoluteEnd(resolvedCalendar!);
                end.InUtc().Year.Should().BeInRange(1, 9999);
                end.InZone(DateTimeZoneProviders.Tzdb[calendar.TimeZoneId]).Year.Should().BeInRange(1, 9999);
            }
        }
        else if (original is null) rows.Should().BeEmpty();
        else
        {
            var unchanged = rows.Should().ContainSingle().Subject;
            unchanged.Duration.Should().Be(Duration.FromHours(4));
            unchanged.Description.Should().Be(originalDescription);
        }
    }

    [HumansTheory]
    [InlineData(false, double.NaN)]
    [InlineData(true, double.NaN)]
    [InlineData(false, double.PositiveInfinity)]
    [InlineData(true, double.PositiveInfinity)]
    [InlineData(false, double.MaxValue)]
    [InlineData(true, double.MaxValue)]
    public async Task AllDayShiftWrites_RefuseUnrepresentableDurationBeforeChangingRows(bool update, double hours)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        var shift = update ? SeedShift(rota, -3) : null;
        if (shift is not null) shift.IsAllDay = true;
        await SaveAllAsync();
        var originalDescription = shift?.Description;

        var result = update
            ? await _service.UpdateShiftAsync(NewUpdateInput(shift!, rota.TeamId, -3) with
            { DurationHours = hours, Description = "Attempted invalid edit", })
            : await _service.CreateShiftAsync(NewShiftInput(rota, -3) with { IsAllDay = true, DurationHours = hours });

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("duration");
        ShiftsDb.ChangeTracker.Clear();
        var rows = await ShiftsDb.Shifts.ToListAsync();
        if (shift is null) rows.Should().BeEmpty();
        else
        {
            var unchanged = rows.Should().ContainSingle().Subject;
            unchanged.Duration.Should().Be(Duration.FromHours(4));
            unchanged.Description.Should().Be(originalDescription);
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllDayShiftWrites_KeepTheIgnoredDurationSentinel(bool update)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        var shift = update ? SeedShift(rota, -3) : null;
        if (shift is not null) shift.IsAllDay = true;
        await SaveAllAsync();

        var result = update
            ? await _service.UpdateShiftAsync(NewUpdateInput(shift!, rota.TeamId, -3) with { DurationHours = 0 })
            : await _service.CreateShiftAsync(NewShiftInput(rota, -3) with { IsAllDay = true, DurationHours = 0 });

        result.Succeeded.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(0.25d, 900)]
    [InlineData(1d / 3600, 1)]
    [InlineData(2.3d, 8280)]
    [InlineData(1.15d, 4140)]
    public async Task CreateShiftAsync_ZeroMinimum_IsAccepted(double hours, int seconds)
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(NewShiftInput(rota, 0) with
        { MinVolunteers = 0, MaxVolunteers = 1, DurationHours = hours, });

        result.Succeeded.Should().BeTrue();
        var shift = await ShiftsDb.Shifts.SingleAsync();
        shift.MinVolunteers.Should().Be(0);
        shift.Duration.Should().Be(Duration.FromSeconds(seconds));
    }

    [HumansTheory]
    [InlineData(RotaPeriod.Build, -14, -1)]
    [InlineData(RotaPeriod.Event, 0, 6)]
    [InlineData(RotaPeriod.Strike, 7, 9)]
    [InlineData(RotaPeriod.All, -14, 9)]
    public async Task CreateShiftAsync_AcceptsBothEdgesOfTheRotaPeriodWindow(
        RotaPeriod period, int firstDay, int lastDay)
    {
        var (_, rota, _) = SeedRotaScenario(period);
        await SaveAllAsync();

        foreach (var dayOffset in new[] { firstDay, lastDay })
        {
            var result = await _service.CreateShiftAsync(NewShiftInput(rota, dayOffset));
            result.Succeeded.Should().BeTrue();
        }

        (await ShiftsDb.Shifts.AsNoTracking().Select(s => s.DayOffset).ToListAsync())
            .Should().BeEquivalentTo([firstDay, lastDay]);
    }

    [HumansTheory]
    [InlineData(RotaPeriod.Build, -15, 0)]
    [InlineData(RotaPeriod.Event, -1, 7)]
    [InlineData(RotaPeriod.Strike, 6, 10)]
    [InlineData(RotaPeriod.All, -15, 10)]
    public async Task CreateShiftAsync_RejectsEitherSideOfTheRotaPeriodWindow(
        RotaPeriod period, int beforeFirst, int afterLast)
    {
        var (_, rota, _) = SeedRotaScenario(period);
        await SaveAllAsync();

        foreach (var dayOffset in new[] { beforeFirst, afterLast })
        {
            var result = await _service.CreateShiftAsync(NewShiftInput(rota, dayOffset));
            result.Succeeded.Should().BeFalse();
            result.Message.Should().Be("Shift date must fall within the rota's period.");
        }

        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateShiftAsync_Fails_WhenMinExceedsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(NewShiftInput(rota, -3) with
        {
            MinVolunteers = 6,
            MaxVolunteers = 5,
        });

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("MinVolunteers cannot exceed MaxVolunteers.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateShiftAsync_Succeeds_WhenMinEqualsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(NewShiftInput(rota, -3) with
        {
            MinVolunteers = 5,
            MaxVolunteers = 5,
        });

        result.Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateShiftAsync_DayOutsideRotaPeriod_Fails()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        var shift = SeedShift(rota, dayOffset: -4);
        await SaveAllAsync();

        var result = await _service.UpdateShiftAsync(NewUpdateInput(shift, rota.TeamId, dayOffset: 0));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Shift date must fall within the rota's period.");
        ShiftsDb.ChangeTracker.Clear();
        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(-4);
    }

    [HumansFact]
    public async Task UpdateShiftAsync_Fails_WhenMinExceedsMax()
    {
        var (_, rota, _) = SeedRotaScenario(RotaPeriod.Build);
        var shift = SeedShift(rota, dayOffset: -4);
        await SaveAllAsync();

        var result = await _service.UpdateShiftAsync(
            NewUpdateInput(shift, rota.TeamId, dayOffset: -3) with { MinVolunteers = 7, MaxVolunteers = 6 });

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("MinVolunteers cannot exceed MaxVolunteers.");
        ShiftsDb.ChangeTracker.Clear();
        (await ShiftsDb.Shifts.AsNoTracking().SingleAsync()).DayOffset.Should().Be(-4);
    }

    private static TeamInfo ToTeamInfo(Team team) =>
        new(
            team.Id, team.Name, team.Description, team.Slug,
            team.IsActive, team.IsSystemTeam, team.SystemTeamType, team.RequiresApproval,
            team.IsPublicPage, team.IsHidden, team.IsPromotedToDirectory, team.CreatedAt,
            Members: [],
            ParentTeamId: team.ParentTeamId);

    private static CreateShiftInput NewShiftInput(Rota rota, int dayOffset) =>
        new(rota.Id, rota.TeamId, "Gate crew", dayOffset, new LocalTime(8, 0), 4, 2, 5,
            AdminOnly: false, IsAllDay: false);

    private static UpdateShiftInput NewUpdateInput(Shift shift, Guid teamId, int dayOffset) =>
        new(shift.Id, teamId, "Gate crew", dayOffset, new LocalTime(8, 0), 4, 2, 5, AdminOnly: false);

    private static Rota NewRota(Guid eventSettingsId, Guid teamId) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventSettingsId = eventSettingsId,
            TeamId = teamId,
            Name = "New Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };

    private EventSettings SeedEventSettings(bool isActive = true)
    {
        var es = new EventSettings
        {
            Id = Guid.NewGuid(),
            IsShiftBrowsingOpen = true,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        Calendars[es.Id] = new TestEventCalendar
        {
            Id = es.Id,
            EventName = "Test Event 2026",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = isActive,
        };
        ShiftsDb.EventSettings.Add(es);
        return es;
    }

    private Team SeedDepartment(
        string name,
        SystemTeamType systemTeamType = SystemTeamType.None,
        Guid? parentTeamId = null)
    {
        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = name,
            Slug = name.ToLowerInvariant().Replace(' ', '-'),
            SystemTeamType = systemTeamType,
            ParentTeamId = parentTeamId,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(team);
        return team;
    }

    private ShiftTag SeedTag(string name)
    {
        var tag = new ShiftTag
        {
            Id = Guid.NewGuid(),
            Name = name,
        };
        ShiftsDb.ShiftTags.Add(tag);
        return tag;
    }

    private Shift SeedShift(Rota rota, int dayOffset)
    {
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = dayOffset,
            StartTime = new LocalTime(8, 0),
            Duration = Duration.FromHours(4),
            MinVolunteers = 2,
            MaxVolunteers = 5,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.Shifts.Add(shift);
        return shift;
    }

    private void SeedSignup(Shift shift, Guid userId, SignupStatus status)
    {
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = userId,
            Status = status,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });
    }

    private (EventSettings Es, Rota Rota, Team Team) SeedRotaScenario(RotaPeriod period)
    {
        var es = SeedEventSettings();
        var team = SeedDepartment("Test Department");
        var rota = NewRota(es.Id, team.Id);
        rota.Period = period;
        rota.Name = "Test Rota";
        rota.EventSettings = es;
        ShiftsDb.Rotas.Add(rota);
        return (es, rota, team);
    }
}
