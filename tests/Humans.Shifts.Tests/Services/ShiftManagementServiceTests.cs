using Humans.Shifts.Services.Dtos;
using Humans.Shifts.Domain;
using Humans.Auth.Contracts;
using Humans.Teams.Domain;
using AwesomeAssertions;
using Humans.Shifts.Services;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Shifts.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using Humans.Permissions.Contracts;
using Humans.Base.Authorization;
using Humans.Users.Contracts;

using Humans.Shifts.Models;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftManagementServiceTests : ShiftsTestHarness
{
    private readonly ITeamService _teamService;
    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly Humans.Settings.Contracts.ISettingsService _settingsService = Substitute.For<Humans.Settings.Contracts.ISettingsService>();
    private readonly ShiftManagementService _service;

    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 12, 0);

    public ShiftManagementServiceTests()
        : base(TestNow)
    {
        Caller.AsUser(Guid.NewGuid());
        _teamService = Substitute.For<ITeamService>();
        var userService = Substitute.For<IUserService>();
        var systemRoleService = Substitute.For<ISystemRoleService>();

        // Default: users looked up by id resolve to the entities seeded in Db
        // so the cross-section signup stitching in GetBrowseShiftsAsync returns the
        // correct DisplayName.
        userService.StubGetUserInfosFromContext(Db);

        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyDictionary<Guid, TeamInfo>>(
                TeamsDb.Teams.AsEnumerable().ToDictionary(
                    t => t.Id,
                    ToTeamInfo)));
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
            .With(systemRoleService)
            .With(_settingsService)
            .Build();

        var repo = new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock);

        _service = new ShiftManagementService(
            repo,
            AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            serviceProvider,
            NewCalendarResolver(),
            Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);
        // The uncached row source: browse reads see the seeded database directly.
        serviceProvider.GetService(typeof(IShiftRotaRows)).Returns(_service);
    }

    private static TeamInfo ToTeamInfo(Team team) =>
        new(
            team.Id, team.Name, team.Description, team.Slug,
            team.IsActive, team.IsSystemTeam, team.SystemTeamType, team.RequiresApproval,
            team.IsPublicPage, team.IsHidden, team.IsPromotedToDirectory, team.CreatedAt,
            Members: [],
            ParentTeamId: team.ParentTeamId);

    [HumansFact]
    public async Task GetMeters_UpcomingGap_MatchesCoordinatorPrompt()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        var viewer = Guid.NewGuid();
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            Rota = rota,
            DayOffset = 1,
            StartTime = new LocalTime(10, 0),
            Duration = Duration.FromHours(4),
            MinVolunteers = 2,
            MaxVolunteers = 5,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.Shifts.Add(shift);
        await SaveAllAsync();
        var team = ToTeamInfo(await TeamsDb.Teams.SingleAsync(team => team.Id == rota.TeamId));
        team.Members.Add(new(Guid.NewGuid(), viewer, "Coordinator", null, TeamMemberRole.Coordinator, TestNow));
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo> { [team.Id] = team });

        var work = (await _service.GetMetersAsync(viewer)).Should().ContainSingle().Subject;
        work.Count.Should().Be(1);
        work.PromptKeys.Should().Contain((ShiftsNotificationSources.ShiftCoverageGap.Name, shift.Id.ToString()));
        (await _service.GetMetersAsync(Guid.NewGuid())).Should().BeEmpty();
        Clock.Advance(Duration.FromDays(400));
        (await _service.GetMetersAsync(viewer)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_Days_OneAllDayShiftEach()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var staffing = new List<DayStaffingInput>
        {
            new(-3, 2, 5),
            new(-2, 2, 5),
            new(-1, 2, 5),
        };

        var result = await _service.CreateBuildStrikeShiftsAsync(new ConfigureBuildStrikeStaffingInput(
            rota.Id,
            rota.TeamId,
            staffing));

        result.Succeeded.Should().BeTrue();

        // StartTime/Duration are stored as the midnight/24h sentinel (don't-care for IsAllDay rows).
        var shifts = await ShiftsDb.Shifts.Where(s => s.RotaId == rota.Id).ToListAsync();
        shifts.Should().HaveCount(3);
        shifts.Should().AllSatisfy(s =>
        {
            s.IsAllDay.Should().BeTrue();
            s.StartTime.Should().Be(LocalTime.Midnight);
            s.Duration.Should().Be(Duration.FromHours(24));
        });
        shifts.Select(s => s.DayOffset).Should().BeEquivalentTo([-3, -2, -1]);
    }

    [HumansFact]
    public async Task CreateShiftAsync_InputMatchesRota_CreatesShift()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(new CreateShiftInput(
            rota.Id,
            rota.TeamId,
            "Gate crew",
            -3,
            new LocalTime(8, 30),
            4,
            2,
            5,
            AdminOnly: true,
            IsAllDay: false));

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Shift created.");
        result.ShiftId.Should().NotBeNull();

        var shift = await ShiftsDb.Shifts.SingleAsync();
        shift.Id.Should().Be(result.ShiftId.Value);
        shift.RotaId.Should().Be(rota.Id);
        shift.Description.Should().Be("Gate crew");
        shift.DayOffset.Should().Be(-3);
        shift.StartTime.Should().Be(new LocalTime(8, 30));
        shift.Duration.Should().Be(Duration.FromHours(4));
        shift.MinVolunteers.Should().Be(2);
        shift.MaxVolunteers.Should().Be(5);
        shift.AdminOnly.Should().BeTrue();
        shift.CreatedAt.Should().Be(TestNow);
        shift.UpdatedAt.Should().Be(TestNow);
    }

    [HumansFact]
    public async Task CreateShiftAsync_ReturnsFailure_WhenDayOffsetOutsideRotaPeriod()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var result = await _service.CreateShiftAsync(new CreateShiftInput(
            rota.Id,
            rota.TeamId,
            "Gate crew",
            0,
            new LocalTime(8, 30),
            4,
            2,
            5,
            AdminOnly: false,
            IsAllDay: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Shift date must fall within the rota's period.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateShiftAsync_InputMatchesRota_UpdatesShift()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        var shift = SeedShift(rota, -4);
        SeedSignup(shift, SeedUser("Builder"), SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.UpdateShiftAsync(new UpdateShiftInput(
            shift.Id,
            rota.TeamId,
            "Updated gate crew",
            -3,
            new LocalTime(9, 15),
            5,
            3,
            6,
            AdminOnly: true));

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Shift updated.");
        result.ShiftId.Should().Be(shift.Id);

        ShiftsDb.ChangeTracker.Clear();
        var updated = await ShiftsDb.Shifts.SingleAsync();
        updated.Description.Should().Be("Updated gate crew");
        updated.DayOffset.Should().Be(-3);
        updated.StartTime.Should().Be(new LocalTime(9, 15));
        updated.Duration.Should().Be(Duration.FromHours(5));
        updated.MinVolunteers.Should().Be(3);
        updated.MaxVolunteers.Should().Be(6);
        updated.AdminOnly.Should().BeTrue();
        updated.UpdatedAt.Should().Be(TestNow);
    }

    [HumansFact]
    public async Task UpdateShiftAsync_ReturnsFailure_WhenShiftBelongsToOtherTeam()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        var shift = SeedShift(rota, -4);
        await SaveAllAsync();

        var result = await _service.UpdateShiftAsync(new UpdateShiftInput(
            shift.Id,
            Guid.NewGuid(),
            "Updated gate crew",
            -3,
            new LocalTime(9, 15),
            5,
            3,
            6,
            AdminOnly: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Shift not found.");

        ShiftsDb.ChangeTracker.Clear();
        var unchanged = await ShiftsDb.Shifts.SingleAsync();
        unchanged.Description.Should().BeNull();
        unchanged.DayOffset.Should().Be(-4);
    }

    [HumansFact(Timeout = 10000)]
    public async Task CreateBuildStrikeShifts_SetsCorrectMinMaxPerDay()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var staffing = new List<DayStaffingInput>
        {
            new(-3, 1, 3),
            new(-2, 4, 8),
            new(-1, 2, 6),
        };

        var result = await _service.CreateBuildStrikeShiftsAsync(new ConfigureBuildStrikeStaffingInput(
            rota.Id,
            rota.TeamId,
            staffing));

        result.Succeeded.Should().BeTrue();

        var shifts = await ShiftsDb.Shifts
            .Where(s => s.RotaId == rota.Id)
            .OrderBy(s => s.DayOffset)
            .ToListAsync();

        shifts[0].MinVolunteers.Should().Be(1);
        shifts[0].MaxVolunteers.Should().Be(3);
        shifts[1].MinVolunteers.Should().Be(4);
        shifts[1].MaxVolunteers.Should().Be(8);
        shifts[2].MinVolunteers.Should().Be(2);
        shifts[2].MaxVolunteers.Should().Be(6);
    }

    [HumansFact]
    public async Task CreateBuildStrikeShifts_RejectsEventPeriodRota()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var staffing = new List<DayStaffingInput>
        {
            new(0, 2, 5),
        };

        var result = await _service.CreateBuildStrikeShiftsAsync(new ConfigureBuildStrikeStaffingInput(
            rota.Id,
            rota.TeamId,
            staffing));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Build/strike shift generation is only for Build or Strike rotas.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GenerateEventShifts_CreatesCartesianProduct()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var timeSlots = new List<ShiftTimeSlotInput>
        {
            new(new LocalTime(8, 0), 4),
            new(new LocalTime(14, 0), 4),
        };

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id,
            rota.TeamId,
            0,
            2,
            timeSlots,
            2,
            5));

        result.Succeeded.Should().BeTrue();

        var shifts = await ShiftsDb.Shifts.Where(s => s.RotaId == rota.Id).ToListAsync();
        shifts.Should().HaveCount(6);
        shifts.Should().AllSatisfy(s => s.IsAllDay.Should().BeFalse());

        shifts.Select(s => s.DayOffset).Distinct().Should().BeEquivalentTo([0, 1, 2]);

        var startTimes = shifts.Select(s => s.StartTime).Distinct().ToList();
        startTimes.Should().HaveCount(2);
        startTimes.Should().Contain(new LocalTime(8, 0));
        startTimes.Should().Contain(new LocalTime(14, 0));
    }

    [HumansFact]
    public async Task GenerateEventShifts_RejectsBuildPeriodRota()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        await SaveAllAsync();

        var timeSlots = new List<ShiftTimeSlotInput>
        {
            new(new LocalTime(8, 0), 4),
        };

        var result = await _service.GenerateEventShiftsAsync(new GenerateEventShiftsInput(
            rota.Id,
            rota.TeamId,
            0,
            2,
            timeSlots,
            2,
            5));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Event shift generation is only for Event-period rotas.");
        ShiftsDb.Shifts.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetShiftByIdAsync_EventWithoutCalendar_StillAnswers()
    {
        // Settings knows no event at all: the ownership read must still find the shift,
        // or deleting/voluntelling an existing shift would 404.
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 2);
        await SaveAllAsync();
        var locator = Substitute.For<IServiceProvider>();
        var service = new ShiftManagementService(
            new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock), AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            locator, new EventCalendarResolver(Substitute.For<Humans.Settings.Contracts.ISettingsService>(), Substitute.For<IShiftManagementRepository>()), Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);
        locator.GetService(typeof(IShiftRotaRows)).Returns(service);

        var found = await service.GetShiftByIdAsync(shift.Id);

        found.Should().NotBeNull();
        found.Shift.Id.Should().Be(shift.Id);
        found.Shift.DayOffset.Should().Be(2);
        found.Rota.Id.Should().Be(rota.Id);
        found.Rota.TeamId.Should().Be(rota.TeamId);
    }

    [HumansFact]
    public async Task GetRotasByDepartmentAsync_Rotas_CarryShiftsWithSignups()
    {
        var (es, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        SeedSignup(shift, SeedUser("Alice"), SignupStatus.Confirmed);
        SeedSignup(shift, SeedUser("Bob"), SignupStatus.Pending);
        SeedSignup(shift, SeedUser("Carol"), SignupStatus.Bailed);
        await SaveAllAsync();

        var rows = await _service.GetRotasByDepartmentAsync(rota.TeamId, es.Id);

        var row = rows.Should().ContainSingle().Subject;
        row.Rota.Id.Should().Be(rota.Id);
        var shiftRow = row.Shifts.Should().ContainSingle().Subject;
        shiftRow.Shift.Id.Should().Be(shift.Id);
        shiftRow.ConfirmedCount.Should().Be(1);
        shiftRow.Signups.Select(s => s.Status).Should().BeEquivalentTo(
            [SignupStatus.Confirmed, SignupStatus.Pending, SignupStatus.Bailed]);
    }

    [HumansFact]
    public async Task UpdateShiftProfileAsync_CreatesTheRowOnceThenUpdatesIt()
    {
        var userId = Guid.NewGuid();

        await _service.UpdateShiftProfileAsync(new ShiftVolunteerProfileInfo(userId, ["Cooking"], [], ["English"]));
        await _service.UpdateShiftProfileAsync(new ShiftVolunteerProfileInfo(userId, ["Driving"], ["Early bird"], []));

        var saved = await ShiftsDb.VolunteerEventProfiles.AsNoTracking()
            .SingleAsync(p => p.UserId == userId);
        saved.Skills.Should().Equal("Driving");
        saved.Quirks.Should().Equal("Early bird");
        saved.Languages.Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false, "member")]
    [Xunit.InlineData(true, "member")]
    [Xunit.InlineData(false, "coordinator")]
    [Xunit.InlineData(true, "coordinator")]
    [Xunit.InlineData(true, "admin")]
    [Xunit.InlineData(true, "unscoped")]
    public async Task GetBrowseShifts_EarlyEntryLock_UsesViewerPrivilege(bool closed, string viewerKind)
    {
        var (es, rota) = SeedRotaScenario(RotaPeriod.Build);
        Calendars[es.Id].EarlyEntryClose = TestNow + Duration.FromSeconds(closed ? 0 : 1);
        var (_, otherRota) = SeedRotaScenario(RotaPeriod.Build);
        otherRota.EventSettingsId = es.Id;
        otherRota.EventSettings = es;
        SeedShift(rota, dayOffset: -1);
        SeedShift(otherRota, dayOffset: -1);
        var viewer = Guid.NewGuid();
        if (viewerKind is "coordinator")
            _permissions.HoldsAsync(viewer, ShiftsPermissions.Approve, new Owner(TeamOwner.Kind, rota.TeamId), Arg.Any<CancellationToken>())
                .Returns(true);
        if (viewerKind is "admin")
            _permissions.HoldsAsync(viewer, ShiftsPermissions.Approve, Arg.Any<Owner>(), Arg.Any<CancellationToken>())
                .Returns(true);
        await SaveAllAsync();
        CallerHoldsAll = false;
        Caller.AsUser(viewer);

        var rows = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(es.Id,
            ViewerUserId: viewerKind is "unscoped" ? null : viewer));

        rows.Should().HaveCount(2);
        rows.Single(r => r.Rota.Id == rota.Id).EarlyEntrySignupsClosed.Should()
            .Be(closed && viewerKind is "member" or "unscoped");
        rows.Single(r => r.Rota.Id == otherRota.Id).EarlyEntrySignupsClosed.Should()
            .Be(closed && viewerKind is not "admin");
    }

    [HumansFact]
    public async Task GetBrowseShifts_IncludeSignups_OnlyConfirmedOrPending()
    {
        var (es, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var confirmedUser = SeedUser("Alice");
        var pendingUser = SeedUser("Bob");
        var bailedUser = SeedUser("Charlie");

        SeedSignup(shift, confirmedUser, SignupStatus.Confirmed);
        SeedSignup(shift, pendingUser, SignupStatus.Pending);
        SeedSignup(shift, bailedUser, SignupStatus.Bailed);
        await SaveAllAsync();

        var results = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(
            es.Id,
            Flags: ShiftBrowseQueryFlags.IncludeSignups));

        results.Should().HaveCount(1);
        var signups = results[0].Signups;
        signups.Should().HaveCount(2);
        signups.Select(s => s.DisplayName).Should().BeEquivalentTo("Alice", "Bob");
    }

    [HumansFact]
    public async Task BrowseDisplayItem_OrdersConfirmedFirstThenNames()
    {
        var (es, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var confirmedUser = SeedUser("Zara");
        var pendingUser = SeedUser("Alice");

        var otherConfirmed = SeedUser("aaron");
        SeedSignup(shift, pendingUser, SignupStatus.Pending);
        SeedSignup(shift, confirmedUser, SignupStatus.Confirmed);
        SeedSignup(shift, otherConfirmed, SignupStatus.Confirmed);
        await SaveAllAsync();

        var results = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(
            es.Id,
            Flags: ShiftBrowseQueryFlags.IncludeSignups));

        var signups = ShiftBrowseMapper.MapToDisplayItem(results[0]).Signups;
        signups.Select(s => s.DisplayName).Should().Equal("aaron", "Zara", "Alice");
        signups.Select(s => s.Status).Should().Equal(
            SignupStatus.Confirmed, SignupStatus.Confirmed, SignupStatus.Pending);
    }

    [HumansFact]
    public async Task GetBrowseShifts_WithoutIncludeSignups_ReturnsEmptySignups()
    {
        var (es, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var user = SeedUser("Alice");
        SeedSignup(shift, user, SignupStatus.Confirmed);
        await SaveAllAsync();

        var results = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(es.Id));

        results.Should().HaveCount(1);
        results[0].Signups.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetBrowseShifts_DepartmentFilter_IncludesUnpromotedSubTeamRotas()
    {
        // Parent department + two children: one unpromoted (rolls up into parent's pie),
        // one promoted to its own pie. Filtering by the parent must return the parent's
        // shifts AND the unpromoted child's shifts, but NOT the promoted child's shifts —
        // the promoted child has its own pie and is filtered to separately.
        var (es, parentRota) = SeedRotaScenario(RotaPeriod.Event);
        var parentTeamId = parentRota.TeamId;

        var unpromotedSubTeam = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Sober Camp",
            Slug = "sober-camp",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = parentTeamId,
            IsPromotedToDirectory = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        var promotedSubTeam = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Interpreters",
            Slug = "interpreters",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = parentTeamId,
            IsPromotedToDirectory = true,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(unpromotedSubTeam);
        TeamsDb.Teams.Add(promotedSubTeam);

        var unpromotedRota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = unpromotedSubTeam.Id,
            Name = "Sober Camp Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        var promotedRota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = promotedSubTeam.Id,
            Name = "Interpreters Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        ShiftsDb.Rotas.Add(unpromotedRota);
        ShiftsDb.Rotas.Add(promotedRota);

        SeedShift(parentRota, dayOffset: 1);
        SeedShift(unpromotedRota, dayOffset: 1);
        SeedShift(promotedRota, dayOffset: 1);
        await SaveAllAsync();

        var results = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(
            es.Id,
            DepartmentId: parentTeamId));

        results.Select(r => r.Shift.RotaId).Should().BeEquivalentTo([
            parentRota.Id,
            unpromotedRota.Id,
        ]);
    }

    [HumansFact]
    public async Task GetBrowseShifts_PromotedSubteamFilter_ReturnsOwnRotas()
    {
        // Filtering by a promoted sub-team must return only its own rotas — not the
        // parent's, not the sibling unpromoted sub-team's. The promoted sub-team has
        // its own pie and behaves as a first-class department for filtering.
        var (es, parentRota) = SeedRotaScenario(RotaPeriod.Event);
        var parentTeamId = parentRota.TeamId;

        var promotedSubTeam = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Interpreters",
            Slug = "interpreters",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = parentTeamId,
            IsPromotedToDirectory = true,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(promotedSubTeam);

        var promotedRota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = promotedSubTeam.Id,
            Name = "Interpreters Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        ShiftsDb.Rotas.Add(promotedRota);

        SeedShift(parentRota, dayOffset: 1);
        SeedShift(promotedRota, dayOffset: 1);
        await SaveAllAsync();

        var results = await _service.GetBrowseShiftsAsync(new ShiftBrowseQuery(
            es.Id,
            DepartmentId: promotedSubTeam.Id));

        results.Select(r => r.Shift.RotaId).Should().BeEquivalentTo([promotedRota.Id]);
    }

    [HumansFact]
    public async Task GetUrgentShifts_DepartmentFilter_IncludesUnpromotedSubTeamRotas()
    {
        // Mirrors the browse-page rollup: filtering urgent shifts by a parent department
        // must include non-promoted sub-team rotas (which roll up into the parent's pie)
        // but exclude promoted sub-teams (which have their own filter).
        var (es, parentRota) = SeedRotaScenario(RotaPeriod.Event);
        var parentTeamId = parentRota.TeamId;

        var unpromotedSubTeam = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Sober Camp",
            Slug = "sober-camp",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = parentTeamId,
            IsPromotedToDirectory = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        var promotedSubTeam = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Interpreters",
            Slug = "interpreters",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = parentTeamId,
            IsPromotedToDirectory = true,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(unpromotedSubTeam);
        TeamsDb.Teams.Add(promotedSubTeam);

        var unpromotedRota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = unpromotedSubTeam.Id,
            Name = "Sober Camp Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        var promotedRota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = promotedSubTeam.Id,
            Name = "Interpreters Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        ShiftsDb.Rotas.Add(unpromotedRota);
        ShiftsDb.Rotas.Add(promotedRota);

        SeedShift(parentRota, dayOffset: 1);
        SeedShift(unpromotedRota, dayOffset: 1);
        SeedShift(promotedRota, dayOffset: 1);
        await SaveAllAsync();

        var results = await _service.GetUrgentShiftsAsync(es.Id, departmentId: parentTeamId);

        results.Select(r => r.Shift.RotaId).Should().BeEquivalentTo([
            parentRota.Id,
            unpromotedRota.Id,
        ]);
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

    private void SeedSignup(Shift shift, User user, SignupStatus status)
    {
        var signup = new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = user.Id,
            Status = status,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.ShiftSignups.Add(signup);
    }

    [HumansFact]
    public async Task SearchAsync_LimitKeepsTheHighestScoringMatch()
    {
        var (settings, _) = SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();
        var exact = new Rota { Id = Guid.NewGuid(), Name = "Kitchen" };
        var candidates = new[] { new Rota { Id = Guid.NewGuid(), Name = "A Kitchen" }, exact };
        var repo = Substitute.For<IShiftManagementRepository>();
        repo.SearchVolunteerVisibleRotasAsync("Kitchen", settings.Id, Arg.Any<CancellationToken>())
            .Returns(candidates);
        var service = new ShiftManagementService(repo, AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            new ServiceLocatorBuilder().Build(), NewCalendarResolver(),
            Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManagementService>.Instance);

        var results = await service.SearchAsync("Kitchen", 1);

        results.Should().ContainSingle().Which.RotaId.Should().Be(exact.Id);
    }

    [HumansFact]
    public async Task SearchAsync_GuidQuery_ResolvesARotaHiddenFromVolunteers()
    {
        // A GUID-query hit skips the visibility filter on purpose: the destination
        // /Shifts?departmentId={teamId} still filters hidden rotas, so the hit is a link, not access.
        // The text-query half needs Postgres ILike and lives in Humans.Integration.Tests.
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        rota.IsVisibleToVolunteers = false;
        await SaveAllAsync();

        var results = await _service.SearchAsync(
            rota.Id.ToString(), int.MaxValue);

        var hit = results.Should().ContainSingle().Subject;
        hit.RotaId.Should().Be(rota.Id);
        hit.Name.Should().Be("Test Rota");
        hit.Score.Should().Be(StringSearchExtensions.ExactNameScore);
    }

    [HumansFact]
    public async Task SearchAsync_UnknownGuid_ReturnsNothing()
    {
        SeedRotaScenario(RotaPeriod.Event);
        await SaveAllAsync();

        var results = await _service.SearchAsync(
            Guid.NewGuid().ToString(), int.MaxValue);

        results.Should().BeEmpty();
    }

    [HumansFact]
    public async Task SearchAsync_NoActiveEvent_ReturnsNothing()
    {
        var results = await _service.SearchAsync(
            "rota", int.MaxValue);

        results.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetBrowseShifts_HiddenRota_OnlyPrivilegedSeeIt()
    {
        // Destination-page half of the GUID search: /Shifts?departmentId={teamId} builds a default
        // ShiftBrowseQuery, which excludes hidden rotas; only privileged viewers add IncludeHidden.
        var (es, rota) = SeedRotaScenario(RotaPeriod.Event);
        rota.IsVisibleToVolunteers = false;
        SeedShift(rota, dayOffset: 1);
        await SaveAllAsync();

        var volunteerView = await _service.GetBrowseShiftsAsync(
            new ShiftBrowseQuery(es.Id, rota.TeamId));
        var privilegedView = await _service.GetBrowseShiftsAsync(
            new ShiftBrowseQuery(es.Id, rota.TeamId, Flags: ShiftBrowseQueryFlags.IncludeHidden));

        volunteerView.Should().BeEmpty();
        privilegedView.Should().ContainSingle().Which.Shift.RotaId.Should().Be(rota.Id);
    }

    private (EventSettings es, Rota rota) SeedRotaScenario(RotaPeriod period)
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
            IsActive = true,
        };
        ShiftsDb.EventSettings.Add(es);

        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Test Department",
            Slug = "test-dept",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = null,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(team);

        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = team.Id,
            Name = "Test Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = period,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.Rotas.Add(rota);

        rota.EventSettings = es;

        return (es, rota);
    }

    [HumansFact]
    public async Task GetOverallCoverageAsync_ReturnsCorrectFilledTotalRatio()
    {
        // Active event with 10 slots across 10 shifts, 7 confirmed signups.
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);

        var shifts = Enumerable.Range(0, 10).Select(_ => new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = 0,
            StartTime = new LocalTime(8, 0),
            Duration = Duration.FromHours(4),
            MinVolunteers = 0,
            MaxVolunteers = 1,
            AdminOnly = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        }).ToList();
        ShiftsDb.Shifts.AddRange(shifts);

        // 7 confirmed signups on the first 7 shifts
        var userId = Guid.NewGuid();
        for (var i = 0; i < 7; i++)
        {
            ShiftsDb.ShiftSignups.Add(new ShiftSignup
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ShiftId = shifts[i].Id,
                Status = SignupStatus.Confirmed,
                CreatedAt = TestNow,
                UpdatedAt = TestNow,
            });
        }

        await SaveAllAsync();

        var (filled, total, ratio) = await _service.GetOverallCoverageAsync();

        filled.Should().Be(7);
        total.Should().Be(10);
        ratio.Should().Be(0.7);
    }

    [HumansFact]
    public async Task Tiles_NoShiftSlots_AvoidsReportingZeroCoverage()
    {
        using var services = new ServiceCollection().AddSingleton<IShiftManagement>(_service).BuildServiceProvider();
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single();

        var value = await tile.Value!(services, CancellationToken.None);

        value!.Display.Should().Be("—");
        value.Detail.Should().Be("no scheduled slots");
    }

    [HumansFact]
    public void Tiles_ShiftTools_CarryTheirDestinationPolicies()
    {
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single();

        tile.Tools.Select(tool => (tool.Label, tool.Controller, tool.Action, tool.Policy)).Should().Equal(
            ("Coverage", "ShiftDashboard", "Index", ShiftsPolicies.DepartmentRead),
            ("Workload", "ShiftWorkloadAdmin", "Index", ShiftsPolicies.Read));
    }

    [HumansFact]
    public async Task GetOverallCoverageAsync_ReturnsZero_WhenNoActiveEvent()
    {
        // No event settings seeded → no active event.
        var (filled, total, ratio) = await _service.GetOverallCoverageAsync();

        filled.Should().Be(0);
        total.Should().Be(0);
        ratio.Should().Be(0d);
    }

    [HumansFact]
    public async Task GetKnobsAsync_NoRowYet_ReturnsNull()
    {
        (await _service.GetKnobsAsync(Guid.NewGuid())).Should().BeNull();
    }

    private static readonly Guid ActorId = Guid.NewGuid();

    [HumansFact]
    public async Task SaveKnobsAsync_NotAdmin_IsDenied()
    {
        CallerHoldsAll = false;

        var act = () => _service.As(Caller, ActorId).SaveKnobsAsync(Guid.NewGuid(), isShiftBrowsingOpen: true,
            new BuildSubPeriodStarts(-28, -20, -10, -3));

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task SaveKnobsAsync_NoRowYet_CreatesOneOnDemand()
    {
        var eventId = Guid.NewGuid();

        await _service.As(Caller, ActorId).SaveKnobsAsync(eventId, isShiftBrowsingOpen: true,
            new BuildSubPeriodStarts(-28, -20, -10, -3));

        ShiftsDb.ChangeTracker.Clear();
        var saved = await ShiftsDb.EventSettings.AsNoTracking().SingleAsync(e => e.Id == eventId);
        saved.IsShiftBrowsingOpen.Should().BeTrue();
        saved.SubPeriodFirstCrewStart.Should().Be(-28);
        saved.SubPeriodSetupWeekStart.Should().Be(-20);
        saved.SubPeriodPreEventWeekStart.Should().Be(-10);
        saved.SubPeriodFinishingWeekendStart.Should().Be(-3);
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftSettingsUpdated, nameof(EventSettings), eventId,
            Arg.Is<string>(d => d.Contains("first crew -28") && d.Contains("finishing weekend -3")),
            ActorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SaveKnobsAsync_RowAlreadyExists_UpdatesItInPlace()
    {
        var existing = new EventSettings
        {
            Id = Guid.NewGuid(),
            IsShiftBrowsingOpen = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.EventSettings.Add(existing);
        await SaveAllAsync();

        await _service.As(Caller, ActorId).SaveKnobsAsync(existing.Id, isShiftBrowsingOpen: true,
            new BuildSubPeriodStarts(-25, -16, -9, -4));

        (await ShiftsDb.EventSettings.CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task FirstKnobsWrite_InitializesShiftsOwnedSubPeriodDefaults()
    {
        var eventId = Guid.NewGuid();

        await _service.SetShiftBrowsingOpenAsync(eventId, true);

        ShiftsDb.ChangeTracker.Clear();
        var created = await ShiftsDb.EventSettings.AsNoTracking()
            .SingleAsync(e => e.Id == eventId);
        created.IsShiftBrowsingOpen.Should().BeTrue();
        created.SubPeriodFirstCrewStart.Should().Be(-25);
        created.SubPeriodSetupWeekStart.Should().Be(-16);
        created.SubPeriodPreEventWeekStart.Should().Be(-9);
        created.SubPeriodFinishingWeekendStart.Should().Be(-4);
    }

    [HumansFact]
    public async Task DeleteRotaAsync_WithConfirmedSignup_Refuses()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var user = SeedUser("Alice");
        SeedSignup(shift, user, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.DeleteRotaAsync(rota.Id, Guid.NewGuid());
        result.ErrorKey.Should().Be("Shifts_Delete_ConfirmedSignups");
        result.ConfirmedSignups.Should().Be(1);
        (await ShiftsDb.Rotas.FindAsync(rota.Id)).Should().NotBeNull();
    }

    [HumansFact]
    public async Task DeleteRotaAsync_OnlyPendingSignups_DeletesThemToo()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Event);
        var shift = SeedShift(rota, dayOffset: 1);
        var user1 = SeedUser("Bob");
        var user2 = SeedUser("Carol");
        var pending1 = new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = user1.Id,
            Status = SignupStatus.Pending,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        var pending2 = new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = user2.Id,
            Status = SignupStatus.Pending,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        await ShiftsDb.ShiftSignups.AddRangeAsync(pending1, pending2);
        await SaveAllAsync();

        var actorUserId = Guid.NewGuid();
        await _service.DeleteRotaAsync(rota.Id, actorUserId);

        // AsNoTracking: the test's context still tracks the seeded rota and signups.
        (await ShiftsDb.Rotas.AsNoTracking()
            .AnyAsync(r => r.Id == rota.Id))
            .Should().BeFalse();
        (await ShiftsDb.ShiftSignups
            .AsNoTracking()
            .Where(s => s.Id == pending1.Id || s.Id == pending2.Id)
            .ToListAsync())
            .Should().BeEmpty();
        foreach (var removed in new[] { pending1, pending2 })
        {
            await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftSignupCancelled, nameof(ShiftSignup), removed.Id,
                Arg.Is<string>(text => text.Contains(rota.Name, StringComparison.Ordinal)
                    && text.Contains("deleted", StringComparison.Ordinal)),
                actorUserId, removed.UserId, "User");
        }
    }

    [HumansFact]
    public async Task MoveRotaToTeamAsync_Move_WritesAuditEntry()
    {
        var (_, rota) = SeedRotaScenario(RotaPeriod.Build);
        SeedSignup(SeedShift(rota, -4), SeedUser("Builder"), SignupStatus.Confirmed);
        await SaveAllAsync();

        var targetTeamId = Guid.NewGuid();
        var actorUserId = Guid.NewGuid();

        var sourceTeam = await TeamsDb.Teams.FirstAsync(t => t.Id == rota.TeamId);
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(ToTeamInfo(sourceTeam));
        _teamService.GetTeamAsync(targetTeamId, Arg.Any<CancellationToken>())
            .Returns(new TeamInfo(
                targetTeamId, "Target Department", null, "target-dept",
                IsActive: true, IsSystemTeam: false, SystemTeamType.None, RequiresApproval: false,
                IsPublicPage: true, IsHidden: false, IsPromotedToDirectory: false,
                CreatedAt: TestNow, Members: []));

        var result = await _service.As(Caller, actorUserId).MoveRotaToTeamAsync(new MoveRotaInput(
            rota.Id,
            rota.TeamId,
            targetTeamId));

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Rota 'Test Rota' moved to Target Department.");
        result.RedirectSlug.Should().Be("target-dept");

        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.RotaMovedToTeam,
            nameof(Rota),
            rota.Id,
            Arg.Any<string>(),
            actorUserId,
            targetTeamId,
            nameof(Team));
    }
}
