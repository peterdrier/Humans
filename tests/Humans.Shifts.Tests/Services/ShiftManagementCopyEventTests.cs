using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Enums;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Data;
using Humans.Shifts.Domain;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftManagementCopyEventTests : ShiftsTestHarness
{
    private static readonly Instant TestNow = Instant.FromUtc(2027, 5, 1, 12, 0);

    private readonly ITeamService _teamService = Substitute.For<ITeamService>();
    private readonly ShiftManagementService _service;
    private readonly TestEventCalendar _source;
    private readonly TestEventCalendar _target;
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly IShiftSignupService _signups = Substitute.For<IShiftSignupService>();

    public ShiftManagementCopyEventTests()
        : base(TestNow)
    {
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyDictionary<Guid, TeamInfo>>(
                TeamsDb.Teams.AsEnumerable().ToDictionary(t => t.Id, ToTeamInfo)));
        _teamService.GetTeamAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(
                TeamsDb.Teams.AsEnumerable().FirstOrDefault(t => t.Id == ci.Arg<Guid>()) is { } t ? ToTeamInfo(t) : null));

        var serviceProvider = new ServiceLocatorBuilder()
            .With(_teamService)
            .With(Substitute.For<IUserService>())
            .With(Substitute.For<ISystemRoleService>())
            .With(Substitute.For<IPermissionService>())
            .With(_signups)
            .Build();

        Caller.AsUser(_actorId);
        _service = new ShiftManagementService(
            new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock),
            AuditLog,
            TestShiftsCaller.Create(Caller, holdsAll: () => CallerHoldsAll),
            serviceProvider,
            NewCalendarResolver(),
            Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);
        serviceProvider.GetService(typeof(IShiftRotaRows)).Returns(_service);

        _source = AddCalendar("Elsewhere 2026", new LocalDate(2026, 7, 13), isActive: false);
        _target = AddCalendar("Elsewhere 2027", new LocalDate(2027, 7, 12), isActive: true);
    }

    [HumansFact]
    public async Task CopyEventRotas_SourceRota_KeepsDayOffsetsInTarget()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Build, -3, -2);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        (await TargetShiftsAsync()).Select(s => s.DayOffset).Should().BeEquivalentTo([-3, -2]);
    }

    [HumansFact]
    public async Task CopyEventRotas_FractionalHourShift_KeepsExactDuration()
    {
        var team = SeedTeam();
        var rota = SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        rota.Shifts.Single().Duration = Duration.FromSeconds(8280);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        (await TargetShiftsAsync()).Single().Duration.Should().Be(Duration.FromSeconds(8280));
    }

    [HumansFact]
    public async Task CopyEventRotas_CopiedRota_IsHiddenFromVolunteers()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        var copied = await TargetRotasAsync();
        copied.Should().ContainSingle().Which.IsVisibleToVolunteers.Should().BeFalse();
        copied[0].Name.Should().Be("Rota");
        copied[0].PracticalInfo.Should().Be("Bring gloves");
        copied[0].Policy.Should().Be(SignupPolicy.RequireApproval);
    }

    [HumansFact]
    public async Task CopyEventRotas_SourceTags_AreCopied()
    {
        var team = SeedTeam();
        var rota = SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "Heavy" };
        rota.Tags.Add(tag);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        var copied = await ShiftsDb.Rotas.AsNoTracking().Include(r => r.Tags)
            .SingleAsync(r => r.EventSettingsId == _target.Id);
        copied.Tags.Select(t => t.Id).Should().Equal(tag.Id);
    }

    [HumansFact]
    public async Task CopyEventRotas_SourceSignups_AreNotCopied()
    {
        var team = SeedTeam();
        var rota = SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = rota.Shifts.Single().Id,
            UserId = Guid.NewGuid(),
            Status = SignupStatus.Confirmed,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        var targetShiftIds = (await TargetShiftsAsync()).Select(s => s.Id).ToList();
        targetShiftIds.Should().ContainSingle();
        (await ShiftsDb.ShiftSignups.CountAsync(s => targetShiftIds.Contains(s.ShiftId))).Should().Be(0);
    }

    [HumansFact]
    public async Task CopyEventRotas_InactiveTeam_IsSkipped()
    {
        var team = SeedTeam(isActive: false);
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        (await TargetRotasAsync()).Should().BeEmpty();
        result.Teams.Should().ContainSingle().Which.Status.Should().Be(TeamCopyStatus.Inactive);
    }

    [HumansFact]
    public async Task CopyEventRotas_SystemTeam_IsSkippedAsInactive()
    {
        var team = SeedTeam(systemTeamType: SystemTeamType.Volunteers);
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        (await TargetRotasAsync()).Should().BeEmpty();
        result.Teams.Should().ContainSingle().Which.Status.Should().Be(TeamCopyStatus.Inactive);
    }

    [HumansFact]
    public async Task CopyEventRotas_TeamWithTargetRotas_IsSkipped()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 1, 2);
        SeedRota(_target.Id, team, RotaPeriod.Event, 3);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        (await TargetShiftsAsync()).Select(s => s.DayOffset).Should().Equal(3);
        result.Teams.Should().ContainSingle().Which.Status.Should().Be(TeamCopyStatus.AlreadyHasRotas);
    }

    [HumansFact]
    public async Task CopyEventRotas_ShiftOutsideRotaPeriod_IsDropped()
    {
        _target.EventEndOffset = 4;
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 4, 5);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        (await TargetShiftsAsync()).Select(s => s.DayOffset).Should().Equal(4);
        result.Dropped.Should().ContainSingle().Which.Should().Be(new DroppedShift("Bar", "Rota", 5));
        result.Teams.Single().Shifts.Should().Be(1);
    }

    [HumansFact]
    public async Task CopyEventRotas_MissingKnobRow_CopiesSourceSubPeriods()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Build, -3);
        ShiftsDb.EventSettings.Local.Single(e => e.Id == _source.Id).SubPeriodFirstCrewStart = -30;
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        var knobs = await ShiftsDb.EventSettings.AsNoTracking().SingleAsync(e => e.Id == _target.Id);
        knobs.SubPeriodFirstCrewStart.Should().Be(-30);
        knobs.IsShiftBrowsingOpen.Should().BeFalse();
    }

    [HumansFact]
    public async Task CopyEventRotas_ExistingKnobRow_IsLeftUnchanged()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Build, -3);
        ShiftsDb.EventSettings.Local.Single(e => e.Id == _source.Id).SubPeriodFirstCrewStart = -30;
        ShiftsDb.EventSettings.Add(new EventSettings
        {
            Id = _target.Id,
            SubPeriodFirstCrewStart = -20,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        var knobs = await ShiftsDb.EventSettings.AsNoTracking().SingleAsync(e => e.Id == _target.Id);
        knobs.SubPeriodFirstCrewStart.Should().Be(-20);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyEventRotas_UnauthorizedCaller_LeavesTargetEmpty(bool signedIn)
    {
        CallerHoldsAll = false;
        if (!signedIn) Caller.AsNobody();
        SeedRota(_source.Id, SeedTeam(), RotaPeriod.Event, 1);
        await SaveAllAsync();

        var act = () => _service.CopyEventRotasAsync(_source.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await TargetRotasAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CopyEventRotas_FutureSource_RefusesWithoutWriting()
    {
        var future = AddCalendar("Elsewhere 2028", new LocalDate(2028, 7, 10), isActive: false);
        SeedRota(future.Id, SeedTeam(), RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(future.Id);

        result.Refusal.Should().NotBeNull();
        (await TargetRotasAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CopyEventRotas_SourceIsTarget_RefusesWithoutWriting()
    {
        var team = SeedTeam();
        SeedRota(_target.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_target.Id);

        result.Refusal.Should().NotBeNull();
        (await TargetRotasAsync()).Should().ContainSingle();
    }

    [HumansFact]
    public async Task CopyEventRotas_NoActiveEvent_RefusesWithoutWriting()
    {
        _target.IsActive = false;
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        result.Refusal.Should().NotBeNull();
        (await TargetRotasAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CopyEventRotas_CopiedTeam_WritesOneAuditEntry()
    {
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        SeedRota(_source.Id, team, RotaPeriod.Event, 2);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftsCopiedFromEvent, "Team", team.Id,
            Arg.Is<string>(d => d.Contains("2 rotas") && d.Contains("2 shifts")), _actorId);
    }

    [HumansFact]
    public async Task CopyEventRotas_CopiedTeam_IsNotified()
    {
        var copiedTeam = SeedTeam();
        var skippedTeam = SeedTeam(isActive: false);
        SeedRota(_source.Id, copiedTeam, RotaPeriod.Event, 1);
        SeedRota(_source.Id, skippedTeam, RotaPeriod.Event, 1);
        await SaveAllAsync();

        await _service.CopyEventRotasAsync(_source.Id);

        await _signups.Received(1).NotifyShiftsReadyAsync(
            Arg.Is<IReadOnlyList<TeamCopyOutcome>>(t => t.Count == 1 && t[0].TeamId == copiedTeam.Id), "Elsewhere 2027");
    }

    [HumansFact]
    public async Task CopyEventRotas_NoticeThrows_CopyStillSaved()
    {
        _signups.NotifyShiftsReadyAsync(Arg.Any<IReadOnlyList<TeamCopyOutcome>>(), Arg.Any<string>())
            .Returns(Task.FromException(new IOException("Notifications down")));
        var team = SeedTeam();
        SeedRota(_source.Id, team, RotaPeriod.Event, 1);
        await SaveAllAsync();

        var result = await _service.CopyEventRotasAsync(_source.Id);

        result.Refusal.Should().BeNull();
        (await TargetRotasAsync()).Should().ContainSingle();
    }

    private TestEventCalendar AddCalendar(string name, LocalDate gateOpening, bool isActive)
    {
        var calendar = new TestEventCalendar
        {
            EventName = name,
            Year = gateOpening.Year,
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = gateOpening,
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = isActive,
        };
        Calendars[calendar.Id] = calendar;
        return calendar;
    }

    private Team SeedTeam(bool isActive = true, SystemTeamType systemTeamType = SystemTeamType.None)
    {
        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Bar",
            Slug = "bar",
            IsActive = isActive,
            SystemTeamType = systemTeamType,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(team);
        return team;
    }

    private Rota SeedRota(Guid eventId, Team team, RotaPeriod period, params int[] days)
    {
        if (ShiftsDb.EventSettings.Local.All(e => e.Id != eventId))
            ShiftsDb.EventSettings.Add(new EventSettings { Id = eventId, CreatedAt = TestNow, UpdatedAt = TestNow });
        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = eventId,
            TeamId = team.Id,
            Name = "Rota",
            PracticalInfo = "Bring gloves",
            Policy = SignupPolicy.RequireApproval,
            Period = period,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        foreach (var day in days)
        {
            rota.Shifts.Add(new Shift
            {
                Id = Guid.NewGuid(),
                RotaId = rota.Id,
                DayOffset = day,
                StartTime = new LocalTime(10, 0),
                Duration = Duration.FromHours(4),
                MinVolunteers = 1,
                MaxVolunteers = 3,
                CreatedAt = TestNow,
                UpdatedAt = TestNow,
            });
        }
        ShiftsDb.Rotas.Add(rota);
        return rota;
    }

    private async Task<List<Rota>> TargetRotasAsync() =>
        await ShiftsDb.Rotas.AsNoTracking().Where(r => r.EventSettingsId == _target.Id).ToListAsync();

    private async Task<List<Shift>> TargetShiftsAsync() =>
        await ShiftsDb.Shifts.AsNoTracking().Where(s => s.Rota.EventSettingsId == _target.Id).ToListAsync();

    private static TeamInfo ToTeamInfo(Team team) =>
        new(
            team.Id, team.Name, team.Description, team.Slug,
            team.IsActive, team.IsSystemTeam, team.SystemTeamType, team.RequiresApproval,
            team.IsPublicPage, team.IsHidden, team.IsPromotedToDirectory, team.CreatedAt,
            Members: [],
            ParentTeamId: team.ParentTeamId);
}
