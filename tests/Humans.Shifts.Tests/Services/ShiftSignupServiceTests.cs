using Humans.Permissions.Contracts;
using Humans.Base.Authorization;
using Humans.Shifts.Services.Dtos;
using System.Globalization;
using System.Resources;
using Humans.Shifts.Domain;
using Humans.Auth.Contracts;
using Humans.Teams.Domain;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Humans.Tickets.Contracts;
using Humans.Camps.Contracts;
using NSubstitute;
using Humans.Shifts.Services;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Base.Enums;
using Humans.Base.Constants;
using Humans.Base.Extensions;
using ShiftSignupService = Humans.Shifts.Services.ShiftSignupService;
using Humans.Teams.Contracts;
using Humans.Notifications.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Data;
using Xunit;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftSignupServiceTests : ShiftsTestHarness
{

    public enum CanonicalNotice { Assignment, CoverageGap }

    [HumansTheory]
    [InlineData(CanonicalNotice.Assignment)]
    [InlineData(CanonicalNotice.CoverageGap)]
    public async Task CanonicalNoticeRecipients_ShiftSignup(CanonicalNotice notice)
    {
        var source = Guid.NewGuid();
        var live = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var id in new[] { source, live, other })
            _users.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(
                UserInfo.Create(new User { Id = id == source ? live : id, PreferredLanguage = "es" }, [], [], null));
        var team = BuildTeamInfoWithCoordinator(Guid.NewGuid(), source);
        team.Members.Add(new(Guid.NewGuid(), live, "Live", null, TeamMemberRole.Coordinator, Instant.MinValue));
        team.Members.Add(new(Guid.NewGuid(), other, "Other", null, TeamMemberRole.Coordinator, Instant.MinValue));
        _teamService.GetTeamAsync(team.Id, Arg.Any<CancellationToken>()).Returns(team);

        var eventId = Guid.NewGuid();
        Calendars[eventId] = new TestEventCalendar
        {
            Id = eventId,
            EventName = "Coverage",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            IsActive = true,
        };
        if (notice == CanonicalNotice.Assignment)
            await _service.SendAssignmentNoticeAsync(source, Guid.NewGuid(), "Shifts_Notification_AssignedDay", "Rota", 1);
        else
            await _service.NotifyCoverageGapAsync(new ShiftSignup { Id = Guid.NewGuid() },
                new Shift { Id = Guid.NewGuid(), MinVolunteers = 1, Rota = new Rota { Id = Guid.NewGuid(), EventSettingsId = eventId, TeamId = team.Id, Name = "Rota" } });

        var recipients = Notifier.ReceivedCalls().SelectMany(call => (IReadOnlyList<Guid>)call.GetArguments()[4]!).ToList();
        recipients.Should().BeEquivalentTo(notice == CanonicalNotice.CoverageGap ? new[] { live, other } : [live]);
    }

    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly ShiftManagementService _shiftMgmt;
    private readonly ShiftRepository _repo;
    private readonly ShiftSignupService _service;
    private readonly ITeamService _teamService;
    private readonly ISystemRoleService _systemRoleService;
    private readonly IStringLocalizer<ShiftsResource> _localizer = Substitute.For<IStringLocalizer<ShiftsResource>>().AddFormatting();
    private readonly IUserService _users = Substitute.For<IUserService>();

    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 12, 0);

    public ShiftSignupServiceTests()
        : base(TestNow)
    {
        _teamService = Substitute.For<ITeamService>();
        _systemRoleService = Substitute.For<ISystemRoleService>();
        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()) with { State = UserState.Active });
        var serviceProvider = new ServiceLocatorBuilder()
            .With(_teamService)
            .With(_teamService)
            .With(_systemRoleService)
            .With<ITicketService>()
            .With(_users)
            .With<ICampService>()
            .Build();

        var shiftRepo = new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock);

        _shiftMgmt = new ShiftManagementService(
            shiftRepo,
            AuditLog,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            serviceProvider,
            NewCalendarResolver(),
            Clock,
            NullLogger<ShiftManagementService>.Instance);
        serviceProvider.GetService(typeof(IShiftRotaRows)).Returns(_shiftMgmt);

        _repo = new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock);
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var resources = new ResourceManager(typeof(ShiftsResource));
        var english = CultureInfo.GetCultureInfo("en");
        foreach (var key in new[] {
            "Shifts_Signup_RangeDuplicate",
            "Shifts_Signup_RangeDuplicateWarning",
            "Shifts_Signup_RangeConflictDays",
            "Shifts_Signup_RangeCapacityDays",
            "Shifts_Signup_RangeEarlyEntryCapacityDays",
            "Shifts_Signup_RangeNothingToAdd",
            "Shifts_Signup_TimeConflict",
            "Shifts_Signup_UnknownTeam",
        })
        {
            _localizer[key].Returns(new LocalizedString(key, resources.GetString(key, english)!));
            _localizer[key, Arg.Any<object[]>()].Returns(call => new LocalizedString(key,
                string.Format(english, resources.GetString(key, english)!, call.Arg<object[]>())));
        }
        _service = new ShiftSignupService(
            _repo,
            Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(),
            AuditLog,
            Notifier,
            serviceProvider,
            Clock,
            NullLogger<ShiftSignupService>.Instance,
            _users,
            TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll),
            _permissions,
            _localizer);
    }

    public enum SignupWrite
    {
        SignUp, Approve, Refuse, Bail, Voluntell, VoluntellRange, NoShow, Remove,
        SignUpRange, ApproveRange, RefuseRange, BailRange, BulkCancel, Merge,
    }

    [HumansTheory]
    [InlineData(SignupWrite.SignUp)]
    [InlineData(SignupWrite.Approve)]
    [InlineData(SignupWrite.Refuse)]
    [InlineData(SignupWrite.Bail)]
    [InlineData(SignupWrite.Voluntell)]
    [InlineData(SignupWrite.VoluntellRange)]
    [InlineData(SignupWrite.NoShow)]
    [InlineData(SignupWrite.Remove)]
    [InlineData(SignupWrite.SignUpRange)]
    [InlineData(SignupWrite.ApproveRange)]
    [InlineData(SignupWrite.RefuseRange)]
    [InlineData(SignupWrite.BailRange)]
    [InlineData(SignupWrite.BulkCancel)]
    [InlineData(SignupWrite.Merge)]
    public async Task SignupWrite_AcknowledgementFails_SkipsAudit(SignupWrite operation)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        rota.IsVisibleToVolunteers = true;
        shift.IsAllDay = operation is SignupWrite.VoluntellRange or SignupWrite.SignUpRange
            or SignupWrite.ApproveRange or SignupWrite.RefuseRange or SignupWrite.BailRange;
        var userId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        var createsSignup = operation is SignupWrite.SignUp or SignupWrite.Voluntell
            or SignupWrite.SignUpRange or SignupWrite.VoluntellRange;
        ShiftSignup? signup = null;
        if (!createsSignup)
        {
            signup = SeedSignup(userId, shift.Id, operation is SignupWrite.Approve or SignupWrite.Refuse
                or SignupWrite.ApproveRange or SignupWrite.RefuseRange ? SignupStatus.Pending : SignupStatus.Confirmed);
            signup.SignupBlockId = blockId;
        }
        await SaveAllAsync();
        if (operation == SignupWrite.NoShow) Clock.Advance(Duration.FromDays(60));
        var failure = new IOException("Persistence acknowledgement failed");
        var options = new DbContextOptionsBuilder<ShiftsDbContext>(
                (DbContextOptions<ShiftsDbContext>)ShiftsDb.GetService<IDbContextOptions>())
            .AddInterceptors(new FailSignupAcknowledgement(failure)).Options;
        await using var db = new ShiftsDbContext(options);
        var repo = new ShiftRepository(ShiftsDbFactory, db, Clock);
        var management = Substitute.For<IShiftManagement>();
        var service = new ShiftSignupService(repo, Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(), AuditLog, Notifier, new ServiceLocatorBuilder().With(_teamService).With(_systemRoleService).Build(),
            Clock, NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);
        Func<Task> write = operation switch
        {
            SignupWrite.SignUp => () => service.SignUpAsync(userId, shift.Id, flags: ShiftSignupRequestFlags.Privileged),
            SignupWrite.Approve => () => service.As(Caller, actorId).ApproveAsync(signup!.Id),
            SignupWrite.Refuse => () => service.As(Caller, actorId).RefuseAsync(signup!.Id, null),
            SignupWrite.Bail => () => service.BailAsync(signup!.Id, userId, null),
            SignupWrite.Voluntell => () => service.As(Caller, actorId).VoluntellAsync(userId, shift.Id),
            SignupWrite.VoluntellRange => () => service.As(Caller, actorId).VoluntellRangeAsync(userId, rota.Id, 1, 1),
            SignupWrite.NoShow => () => service.As(Caller, actorId).MarkNoShowAsync(signup!.Id),
            SignupWrite.Remove => () => service.As(Caller, actorId).RemoveSignupAsync(signup!.Id, null),
            SignupWrite.SignUpRange => () => service.SignUpRangeAsync(userId, rota.Id, 1, 1, flags: ShiftSignupRequestFlags.Privileged),
            SignupWrite.ApproveRange => () => service.As(Caller, actorId).ApproveRangeAsync(blockId),
            SignupWrite.RefuseRange => () => service.As(Caller, actorId).RefuseRangeAsync(blockId, null),
            SignupWrite.BailRange => () => service.As(Caller, userId).BailRangeAsync(blockId),
            SignupWrite.BulkCancel => () => service.CancelActiveSignupsForUserAsync(userId, "Cancelled"),
            SignupWrite.Merge => () => service.ReassignAsync(userId, actorId, actorId, TestNow, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        (await write.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
        await using var persisted = await ShiftsDbFactory.CreateDbContextAsync();
        var saved = await persisted.ShiftSignups.SingleAsync();
        saved.UserId.Should().Be(operation == SignupWrite.Merge ? actorId : userId);
        saved.Status.Should().Be(operation switch
        {
            SignupWrite.Refuse or SignupWrite.RefuseRange => SignupStatus.Refused,
            SignupWrite.Bail or SignupWrite.BailRange => SignupStatus.Bailed,
            SignupWrite.NoShow => SignupStatus.NoShow,
            SignupWrite.Remove or SignupWrite.BulkCancel => SignupStatus.Cancelled,
            _ => SignupStatus.Confirmed,
        });
    }

    public enum ErasureSave
    {
        ClearReasons = 1, CancelSignups = 2, DeleteProfile = 3, DeleteTracking = 4, DeleteTags = 5,
    }

    [HumansTheory]
    [InlineData(ErasureSave.ClearReasons)]
    [InlineData(ErasureSave.CancelSignups)]
    [InlineData(ErasureSave.DeleteProfile)]
    [InlineData(ErasureSave.DeleteTracking)]
    [InlineData(ErasureSave.DeleteTags)]
    public async Task Erasure_AnyCommittedStepFails_KeepsEarlierSteps(ErasureSave failingSave)
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        signup.StatusReason = "Private note";
        ShiftsDb.VolunteerEventProfiles.Add(new VolunteerEventProfile
        { Id = Guid.NewGuid(), UserId = userId, CreatedAt = TestNow, UpdatedAt = TestNow });
        ShiftsDb.GeneralAvailability.Add(new GeneralAvailability
        { Id = Guid.NewGuid(), UserId = userId, EventSettingsId = es.Id, CreatedAt = TestNow, UpdatedAt = TestNow });
        var tag = new ShiftTag { Id = Guid.NewGuid(), Name = "Cooking" };
        ShiftsDb.ShiftTags.Add(tag);
        ShiftsDb.VolunteerTagPreferences.Add(new VolunteerTagPreference { UserId = userId, ShiftTagId = tag.Id });
        await SaveAllAsync();
        var failure = new IOException("Erasure acknowledgement failed");
        var options = new DbContextOptionsBuilder<ShiftsDbContext>(
                (DbContextOptions<ShiftsDbContext>)ShiftsDb.GetService<IDbContextOptions>())
            .AddInterceptors(new FailSignupAcknowledgement(failure, (int)failingSave)).Options;
        await using var db = new ShiftsDbContext(options);
        var repo = new ShiftRepository(new TestDbContextFactory<ShiftsDbContext>(options), db, Clock);
        var service = new ShiftSignupService(repo, new VolunteerTrackingRepository(db),
            NewCalendarResolver(), AuditLog, Notifier, new ServiceLocatorBuilder().Build(), Clock, NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);

        Func<Task> erase = () => service.EraseForUserAsync(userId, CancellationToken.None);

        (await erase.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        await using var persisted = await ShiftsDbFactory.CreateDbContextAsync();
        (await persisted.ShiftSignups.SingleAsync()).StatusReason.Should()
            .Be(failingSave == ErasureSave.ClearReasons ? null : "Account deletion");
        if (failingSave >= ErasureSave.CancelSignups)
            (await persisted.ShiftSignups.SingleAsync()).Status.Should().Be(SignupStatus.Cancelled);
        if (failingSave >= ErasureSave.DeleteProfile)
            (await persisted.VolunteerEventProfiles.CountAsync()).Should().Be(0);
        if (failingSave >= ErasureSave.DeleteTracking)
            (await persisted.GeneralAvailability.CountAsync()).Should().Be(0);
        if (failingSave >= ErasureSave.DeleteTags)
            (await persisted.VolunteerTagPreferences.CountAsync()).Should().Be(0);
    }

    private sealed class FailSignupAcknowledgement(IOException failure, int saveNumber = 1) : SaveChangesInterceptor
    {
        private int _saved;
        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            ++_saved == saveNumber ? throw failure : ValueTask.FromResult(result);
    }

    [HumansFact]
    public async Task ContributeForUserAsync_IncludesSignupLastUpdateWithoutAReview()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftId = shift.Id,
            Status = SignupStatus.Cancelled,
            CreatedAt = TestNow,
            UpdatedAt = TestNow + Duration.FromHours(1),
            StatusReason = "Shift cancelled",
        });
        await ShiftsDb.SaveChangesAsync();
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);
        var slice = slices.Single(x => string.Equals(x.SectionName, "ShiftSignups", StringComparison.Ordinal));
        var signup = System.Text.Json.JsonSerializer.SerializeToElement(slice.Data).EnumerateArray().Single();
        signup.GetProperty("CreatedAt").GetString().Should().Be("2026-06-15T12:00:00Z");
        signup.GetProperty("UpdatedAt").GetString().Should().Be("2026-06-15T13:00:00Z");
        signup.GetProperty("ReviewedAt").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        signup.GetProperty("StatusReason").GetString().Should().Be("Shift cancelled");
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_Export_IncludesBuildStatuses(bool archivedId)
    {
        var (firstEvent, _, _) = SeedShiftScenario(SignupPolicy.Public);
        var (secondEvent, _, _) = SeedShiftScenario(SignupPolicy.Public);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var coordinator = Guid.NewGuid();
        ShiftsDb.VolunteerBuildStatuses.AddRange(
            new VolunteerBuildStatus
            {
                Id = Guid.NewGuid(),
                UserId = source,
                EventSettingsId = firstEvent.Id,
                BarrioSetupStartDate = new LocalDate(2026, 6, 20),
                Notes = "Setup plan",
                SetByUserId = coordinator,
                SetAt = TestNow,
                DayOffs = [new DayOffEntry(-3, "Rest", coordinator, TestNow)],
            },
            new VolunteerBuildStatus { Id = Guid.NewGuid(), UserId = target, EventSettingsId = secondEvent.Id },
            new VolunteerBuildStatus { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), EventSettingsId = firstEvent.Id, Notes = "Other human" });
        await SaveAllAsync();
        var info = UserFixtures.MakeUserInfo(target) with { MergedUserIds = [source] };
        _users.GetUserInfoAsync(source, Arg.Any<CancellationToken>()).Returns(info);
        _users.GetUserInfoAsync(target, Arg.Any<CancellationToken>()).Returns(info);
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>());
        var service = new ShiftSignupService(_repo, new VolunteerTrackingRepository(ShiftsDb),
            NewCalendarResolver(), AuditLog, Notifier, new ServiceLocatorBuilder().With(_teamService).Build(), Clock,
            NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);

        var slices = await service.ContributeForUserAsync(archivedId ? source : target, CancellationToken.None);

        var slice = slices.Should().ContainSingle(x => string.Equals(x.SectionName, "VolunteerBuildStatuses", StringComparison.Ordinal)).Which;
        var rows = System.Text.Json.JsonSerializer.SerializeToElement(slice.Data).EnumerateArray().ToList();
        rows.Should().HaveCount(2);
        rows.Select(x => x.GetProperty("EventSettingsId").GetGuid()).Should().BeEquivalentTo([firstEvent.Id, secondEvent.Id]);
        var setup = rows.Single(x => x.GetProperty("EventSettingsId").GetGuid() == firstEvent.Id);
        setup.GetProperty("BarrioSetupStartDate").GetString().Should().Be("2026-06-20");
        setup.GetProperty("Notes").GetString().Should().Be("Setup plan");
        setup.GetProperty("SetAt").GetString().Should().Be("2026-06-15T12:00:00Z");
        var dayOff = setup.GetProperty("DayOffs").EnumerateArray().Single();
        dayOff.GetProperty("DayOffset").GetInt32().Should().Be(-3);
        dayOff.GetProperty("Reason").GetString().Should().Be("Rest");
        dayOff.GetProperty("MarkedAt").GetString().Should().Be("2026-06-15T12:00:00Z");
        ShiftSignupService.Erasure.Should().ContainKey("VolunteerBuildStatuses");
        ShiftSignupService.Erasure["VolunteerBuildStatuses"].Should().BeNull();
    }

    [HumansTheory]
    [InlineData("signup", "signup", true)]
    [InlineData("signup", "signup", false)]
    [InlineData("range", "voluntell-range", true)]
    [InlineData("voluntell", "range", true)]
    [InlineData("approve", "signup", false)]
    [InlineData("approve-range", "signup", false)]
    public async Task ConcurrentEnrollment_Guards_StillHold(
        string firstPath, string secondPath, bool sameUser)
    {
        var calendar = new EventSettings
        {
            Id = Guid.NewGuid(),
            IsShiftBrowsingOpen = true,
        };
        Calendars[calendar.Id] = new TestEventCalendar
        {
            Id = calendar.Id,
            EventName = "Test Event",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = true,
        };
        ShiftsDb.EventSettings.Add(calendar);
        await ShiftsDb.SaveChangesAsync();
        var pause = new PauseFirstEnrollmentSave();
        var options = new DbContextOptionsBuilder<ShiftsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(pause).Options;
        var factory = new TestDbContextFactory<ShiftsDbContext>(options);
        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = calendar.Id,
            TeamId = Guid.NewGuid(),
            Name = "Event rota",
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
        };
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = 1,
            IsAllDay = true,
            MinVolunteers = 0,
            MaxVolunteers = sameUser ? 2 : 1,
        };
        var firstUserId = Guid.NewGuid();
        var secondUserId = sameUser ? firstUserId : Guid.NewGuid();
        var pendingId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        await using (var seed = new ShiftsDbContext(options))
        {
            seed.EventSettings.Add(new EventSettings { Id = calendar.Id, IsShiftBrowsingOpen = true });
            seed.Rotas.Add(rota);
            seed.Shifts.Add(shift);
            if (firstPath.StartsWith("approve", StringComparison.Ordinal))
                seed.ShiftSignups.Add(new ShiftSignup
                {
                    Id = pendingId,
                    ShiftId = shift.Id,
                    UserId = firstUserId,
                    SignupBlockId = blockId,
                    Status = SignupStatus.Pending,
                    CreatedAt = TestNow,
                    UpdatedAt = TestNow,
                });
            await seed.SaveChangesAsync();
        }
        pause.Armed = true;
        await using var firstDb = new ShiftsDbContext(options);
        await using var secondDb = new ShiftsDbContext(options);
        var services = new ServiceLocatorBuilder().With(_teamService).Build();
        ShiftSignupService NewService(ShiftsDbContext db) => new(
            new ShiftRepository(factory, db, Clock), new VolunteerTrackingRepository(db),
            NewCalendarResolver(), AuditLog, Notifier,
            services, Clock,
            NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions,
            _localizer);
        Task<SignupResult> EnrollAsync(ShiftSignupService service, string path, Guid userId) => path switch
        {
            "signup" => service.SignUpAsync(userId, shift.Id),
            "range" => service.SignUpRangeAsync(userId, rota.Id, 1, 1),
            "voluntell" => service.As(Caller, Guid.NewGuid()).VoluntellAsync(userId, shift.Id),
            "voluntell-range" => service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(userId, rota.Id, 1, 1),
            "approve" => service.As(Caller, Guid.NewGuid()).ApproveAsync(pendingId),
            _ => service.As(Caller, Guid.NewGuid()).ApproveRangeAsync(blockId),
        };
        var first = EnrollAsync(NewService(firstDb), firstPath, firstUserId);
        Task<SignupResult> second;
        try
        {
            await Task.WhenAny(first, pause.Entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (first.IsCompleted) await first;
            pause.Entered.Task.IsCompleted.Should().BeTrue("the first enrollment save must be paused");
            second = EnrollAsync(NewService(secondDb), secondPath, secondUserId);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        var results = await Task.WhenAll(first, second);

        await using var stored = new ShiftsDbContext(options);
        var signup = (await stored.ShiftSignups.ToListAsync()).Should().ContainSingle().Subject;
        signup.UserId.Should().Be(firstUserId);
        signup.Status.Should().Be(SignupStatus.Confirmed);
        results[0].Success.Should().BeTrue();
        results[1].Success.Should().BeFalse();
        results[1].Error.Should().NotBeNullOrWhiteSpace();
    }

    private sealed class PauseFirstEnrollmentSave : SaveChangesInterceptor
    {
        private int _paused;
        public bool Armed { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<ShiftSignup>().Any(entry =>
                    entry.State == EntityState.Added
                    || (entry.State == EntityState.Modified && entry.Entity.Status == SignupStatus.Confirmed))
                && Interlocked.CompareExchange(ref _paused, 1, 0) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [HumansFact]
    public async Task SignUpRange_AllDuplicate_ErrorIsLocalized()
    {
        var (resources, spanish) = LocalizeRangeSummaries();
        var (userId, rotaId) = await SeedDuplicateRangeAsync(seedSecondDay: false);

        var result = await _service.SignUpRangeAsync(userId, rotaId, -3, -2, flags: ShiftSignupRequestFlags.None);

        result.Error.Should().Be(resources.GetString("Shifts_Signup_RangeDuplicate", spanish));
    }

    [HumansFact]
    public async Task SignUpRange_NothingToAdd_ErrorIsLocalized()
    {
        var (resources, spanish) = LocalizeRangeSummaries();
        var (userId, rotaId) = await SeedDuplicateRangeAsync(seedSecondDay: false);

        var result = await _service.SignUpRangeAsync(userId, rotaId, -3, -2, flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Error.Should().Contain(resources.GetString("Shifts_Signup_RangeNothingToAdd", spanish)!);
    }

    [HumansFact]
    public async Task SignUpRange_PartialDuplicate_WarningIsLocalized()
    {
        LocalizeRangeSummaries();
        var (userId, rotaId) = await SeedDuplicateRangeAsync(seedSecondDay: true);

        var result = await _service.SignUpRangeAsync(userId, rotaId, -3, -2, flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeTrue();
        result.Warning.Should().StartWith("Ya te has apuntado para estos días:");
    }

    private (ResourceManager Resources, CultureInfo Spanish) LocalizeRangeSummaries()
    {
        var resources = new ResourceManager(typeof(ShiftsResource));
        var spanish = CultureInfo.GetCultureInfo("es");
        foreach (var key in new[] { "Shifts_Signup_RangeDuplicate", "Shifts_Signup_RangeNothingToAdd" })
            _localizer[key].Returns(new LocalizedString(key, resources.GetString(key, spanish)!));
        const string warningKey = "Shifts_Signup_RangeDuplicateWarning";
        _localizer[warningKey, Arg.Any<object[]>()].Returns(call => new LocalizedString(warningKey,
            string.Format(spanish, resources.GetString(warningKey, spanish)!, call.Arg<object[]>())));
        return (resources, spanish);
    }

    private async Task<(Guid UserId, Guid RotaId)> SeedDuplicateRangeAsync(bool seedSecondDay)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        var first = SeedAllDayShift(rota, -3);
        if (seedSecondDay)
            SeedAllDayShift(rota, -2);
        var userId = Guid.NewGuid();
        SeedSignup(userId, first.Id, SignupStatus.Confirmed);
        await SaveAllAsync();
        return (userId, rota.Id);
    }

    [HumansTheory]
    [InlineData(null, false)]
    [InlineData(UserState.Bare, false)]
    [InlineData(UserState.Suspended, false)]
    [InlineData(UserState.AdminSuspended, false)]
    [InlineData(UserState.Rejected, false)]
    [InlineData(UserState.DeletePending, false)]
    [InlineData(UserState.Deleted, false)]
    [InlineData(UserState.Merged, false)]
    [InlineData(null, true)]
    [InlineData(UserState.Bare, true)]
    [InlineData(UserState.Suspended, true)]
    [InlineData(UserState.AdminSuspended, true)]
    [InlineData(UserState.Rejected, true)]
    [InlineData(UserState.DeletePending, true)]
    [InlineData(UserState.Deleted, true)]
    [InlineData(UserState.Merged, true)]
    public async Task SelfSignup_NonActiveAccount_DoesNotWriteOrNotify(UserState? state, bool range)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(state is { } actualState
                ? UserFixtures.MakeUserInfo(userId) with { State = actualState }
                : null);
        await SaveAllAsync();

        foreach (var flags in new[]
        {
            ShiftSignupRequestFlags.None,
            ShiftSignupRequestFlags.Privileged,
            ShiftSignupRequestFlags.SkipConflicts,
            ShiftSignupRequestFlags.Privileged | ShiftSignupRequestFlags.SkipConflicts,
        })
        {
            var result = range
                ? await _service.SignUpRangeAsync(userId, rota.Id, -3, -1, userId, flags)
                : await _service.SignUpAsync(userId, shift.Id, userId, flags);

            result.Success.Should().BeFalse($"{state?.ToString() ?? "missing user"} cannot self-sign up with {flags}");
            result.Error.Should().Be("Shifts_AccountCannotSignUp");
            (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(0);
            AuditLog.ReceivedCalls().Should().BeEmpty();
            Notifier.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUp_PublicPolicy_CreatesConfirmed(bool mergedAlias)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var inputId = mergedAlias ? Guid.NewGuid() : userId;
        _users.GetUserInfoAsync(inputId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(userId) with { State = UserState.Active });
        await SaveAllAsync();

        var result = await _service.SignUpAsync(inputId, shift.Id);

        result.Success.Should().BeTrue();
        Saved(result).UserId.Should().Be(userId);
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);
        Saved(result).ReviewedByUserId.Should().Be(userId);
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SignUp_RequireApprovalPolicy_CreatesPending(bool range, bool privileged)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        if (range)
        {
            rota.Period = RotaPeriod.Strike;
            shift = SeedAllDayShift(rota, 1);
        }
        var userId = Guid.NewGuid();
        var flags = privileged ? ShiftSignupRequestFlags.Privileged : ShiftSignupRequestFlags.None;
        await SaveAllAsync();

        var result = range
            ? await _service.SignUpRangeAsync(userId, rota.Id, 1, 1, flags: flags)
            : await _service.SignUpAsync(userId, shift.Id, flags: flags);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Pending);
        Saved(result).ReviewedByUserId.Should().BeNull();
        Saved(result).ReviewedAt.Should().BeNull();
        if (range) Saved(result).SignupBlockId.Should().NotBeNull();
        else Saved(result).SignupBlockId.Should().BeNull();
        await _permissions.Received(1).HoldsAsync(userId, ShiftsPermissions.Manage, Arg.Any<Owner>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SignUp_DuplicateSignup_ReturnsError()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        const string key = "Shifts_Signup_AlreadySignedUp";
        _localizer[key].Returns(new LocalizedString(key, "translated duplicate rejection"));
        var result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("translated duplicate rejection");
    }

    [HumansFact]
    public async Task SignUp_OverlappingShift_ReturnsError()
    {
        var (es, rota, shift1) = SeedShiftScenario(SignupPolicy.Public);
        // Create a second shift at overlapping time (same day, same start)
        var shift2 = SeedShift(rota, dayOffset: 1, startHour: 10, durationHours: 4);
        var userId = Guid.NewGuid();
        SeedSignup(userId, shift1.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        using var culture = new CultureScope(CultureCatalog.DefaultCultureCode);
        LocalizeSignupMessages();
        // shift1: day 1, 10:00-14:00 — shift2: day 1, 10:00-14:00 (identical times)
        var result = await _service.SignUpAsync(userId, shift2.Id);

        result.Success.Should().BeFalse();
        var resources = new ResourceManager(typeof(ShiftsResource));
        var expected = string.Format(CultureInfo.CurrentUICulture,
            resources.GetString("Shifts_Signup_TimeConflict", CultureInfo.CurrentUICulture)!,
            rota.Name, resources.GetString("Shifts_Signup_UnknownTeam", CultureInfo.CurrentUICulture),
            Calendars[es.Id].GateOpeningDate.PlusDays(shift1.DayOffset).At(shift1.StartTime)
                .ToMonthDayTime());
        result.Error.Should().Be(expected);
    }

    [HumansFact]
    public async Task SignUp_AllDayAfterNightWatch_DoesNotConflict()
    {
        // All-day rows resolve their absolute window to 08:00/18:00, so a night watch
        // ending at 02:00 does not overlap the next day's all-day shift.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Strike;
        // Night watch: day 0, 22:00-02:00 (next day) — 4h
        var nightWatch = SeedShift(rota, dayOffset: 0, startHour: 22, durationHours: 4);
        // All-day strike shift on the following day; stored as midnight/24h sentinel (don't-care)
        var allDay = SeedAllDayShift(rota, dayOffset: 1);
        var userId = Guid.NewGuid();
        SeedSignup(userId, nightWatch.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, allDay.Id);

        result.Success.Should().BeTrue();
        result.Error.Should().BeNull();
    }

    [HumansFact]
    public async Task SignUp_EarlyShiftBeforeAllDay_DoesNotConflict()
    {
        // All-day shifts resolve to an 08:00-18:00 window, so an early-morning shift
        // (03:00-07:00) on the same calendar day has no overlap.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Strike;
        // Early shift: day 0, 03:00-07:00 — ends one hour before all-day window starts
        var earlyShift = SeedShift(rota, dayOffset: 0, startHour: 3, durationHours: 4);
        // All-day shift on the same day (08:00-18:00 computed)
        var allDay = SeedAllDayShift(rota, dayOffset: 0);
        var userId = Guid.NewGuid();
        SeedSignup(userId, allDay.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, earlyShift.Id);

        result.Success.Should().BeTrue();
        result.Error.Should().BeNull();
    }

    [HumansFact]
    public async Task SignUp_VolunteerWhenSystemClosed_ReturnsError()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        es.IsShiftBrowsingOpen = false;
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_BrowsingClosed");
    }

    [HumansFact]
    public async Task SignUp_VolunteerOnAdminOnlyShift_ReturnsError()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.AdminOnly = true;
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_Restricted");
    }

    [HumansFact]
    public async Task HiddenRota_SingleSelfSignup_RefusesWithoutWrites()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = await HideRotaFromUnrelatedApproverAsync(rota);

        var result = await _service.SignUpAsync(userId, shift.Id);

        await AssertHiddenRotaRefusedAsync(result.Success, result.Error, "Shifts_Signup_Restricted");
    }

    [HumansFact]
    public async Task HiddenRota_RangeSelfSignup_RefusesWithoutWrites()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Strike;
        SeedAllDayShift(rota, 1);
        var userId = await HideRotaFromUnrelatedApproverAsync(rota);

        var result = await _service.SignUpRangeAsync(userId, rota.Id, 1, 1);

        await AssertHiddenRotaRefusedAsync(result.Success, result.Error, "Shifts_Signup_RangeRestricted");
    }

    [HumansFact]
    public async Task HiddenRota_ToggleSelfSignup_RefusesWithoutWrites()
    {
        var (es, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = await HideRotaFromUnrelatedApproverAsync(rota);

        var result = (await _service.ToggleDayAsync(userId, shift.Id, es.Id, privileged: false)).Result;

        await AssertHiddenRotaRefusedAsync(result.Success, result.Error, "Shifts_Signup_Restricted");
    }

    private async Task<Guid> HideRotaFromUnrelatedApproverAsync(Rota rota)
    {
        rota.IsVisibleToVolunteers = false;
        var userId = Guid.NewGuid();
        // Approving on another department grants no access to this hidden rota.
        _permissions.HoldsAsync(userId, ShiftsPermissions.Manage, new Owner(TeamOwner.Kind, Guid.NewGuid()), Arg.Any<CancellationToken>())
            .Returns(true);
        await SaveAllAsync();
        return userId;
    }

    private async Task AssertHiddenRotaRefusedAsync(bool success, string? error, string expectedError)
    {
        success.Should().BeFalse();
        error.Should().Be(expectedError);
        (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task HiddenRota_ExistingPrivilegedSignupPathsRemainAvailable(bool range, bool departmentCoordinator)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        rota.IsVisibleToVolunteers = false;
        if (range)
        {
            rota.Period = RotaPeriod.Strike;
            shift = SeedAllDayShift(rota, 1);
        }
        var userId = Guid.NewGuid();
        if (departmentCoordinator)
            _permissions.HoldsAsync(userId, ShiftsPermissions.Manage, new Owner(TeamOwner.Kind, rota.TeamId), Arg.Any<CancellationToken>())
                .Returns(true);
        var flags = departmentCoordinator ? ShiftSignupRequestFlags.None : ShiftSignupRequestFlags.Privileged;
        await SaveAllAsync();

        var result = range
            ? await _service.SignUpRangeAsync(userId, rota.Id, 1, 1, flags: flags)
            : await _service.SignUpAsync(userId, shift.Id, flags: flags);

        result.Success.Should().BeTrue();
        (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(1);
        await _permissions.Received(departmentCoordinator ? 1 : 0)
            .HoldsAsync(userId, ShiftsPermissions.Manage, Arg.Any<Owner>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SignUp_ShiftAtMaxVolunteers_ReturnsError()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        for (var i = 0; i < shift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpAsync(Guid.NewGuid(), shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_AtCapacity");
        (await ShiftsDb.ShiftSignups.CountAsync(
            s => s.ShiftId == shift.Id && s.Status == SignupStatus.Confirmed)).Should().Be(shift.MaxVolunteers);
    }

    [HumansFact]
    public async Task SignUp_NonPrivilegedAfterEeClose_ReturnsError()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.DayOffset = -1;
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_EarlyEntryClosed");
    }

    [HumansFact]
    public async Task SignUp_PrivilegedAfterEeClose_Succeeds()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.DayOffset = -1;
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id, flags: ShiftSignupRequestFlags.Privileged);

        result.Success.Should().BeTrue();
    }

    [HumansFact]
    public async Task Approve_FromPending_SetsConfirmed()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
        var reviewerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).ApproveAsync(signup.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);
        Saved(result).ReviewedByUserId.Should().Be(reviewerId);
    }

    [HumansFact]
    public async Task Approve_RevalidatesOverlap_ReturnsWarning()
    {
        var (_, rota, shift1) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var shift2 = SeedShift(rota, dayOffset: 1, startHour: 10, durationHours: 4);
        var userId = Guid.NewGuid();
        // User has confirmed signup for shift1
        SeedSignup(userId, shift1.Id, SignupStatus.Confirmed);
        // User has pending signup for shift2 (same time slot)
        var pendingSignup = SeedSignup(userId, shift2.Id, SignupStatus.Pending);
        var reviewerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).ApproveAsync(pendingSignup.Id);

        // Approve succeeds (overlap is a warning, not a blocker at approval)
        result.Success.Should().BeTrue();
        result.Warning.Should().Contain("Time conflict");
    }

    [HumansFact]
    public async Task Approve_ShiftAtMaxVolunteers_IsRefused()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        for (var i = 0; i < shift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        var pendingSignup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).ApproveAsync(pendingSignup.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("at capacity");
        (await ShiftsDb.ShiftSignups.SingleAsync(s => s.Id == pendingSignup.Id))
            .Status.Should().Be(SignupStatus.Refused);
    }

    [HumansFact]
    public async Task Approve_NotApprover_IsDenied()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync();
        CallerHoldsAll = false;

        var act = () => _service.As(Caller, Guid.NewGuid()).ApproveAsync(signup.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.FindAsync([signup.Id]))!.Status.Should().Be(SignupStatus.Pending);
    }

    [HumansFact]
    public async Task Refuse_NotApprover_IsDenied()
    {
        var (service, signup) = await SeedNonApproverAsync(SignupStatus.Pending);

        await service.Invoking(s => s.RefuseAsync(signup.Id, null)).Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.FindAsync([signup.Id]))!.Status.Should().Be(SignupStatus.Pending);
    }

    [HumansFact]
    public async Task MarkNoShow_NotApprover_IsDenied()
    {
        var (service, signup) = await SeedNonApproverAsync(SignupStatus.Confirmed);

        await service.Invoking(s => s.MarkNoShowAsync(signup.Id)).Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.FindAsync([signup.Id]))!.Status.Should().Be(SignupStatus.Confirmed);
    }

    [HumansFact]
    public async Task RemoveSignup_NotApprover_IsDenied()
    {
        var (service, signup) = await SeedNonApproverAsync(SignupStatus.Confirmed);

        await service.Invoking(s => s.RemoveSignupAsync(signup.Id, null)).Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.FindAsync([signup.Id]))!.Status.Should().Be(SignupStatus.Confirmed);
    }

    private async Task<(ShiftSignupService Service, ShiftSignup Signup)> SeedNonApproverAsync(SignupStatus status)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, status);
        await SaveAllAsync();
        CallerHoldsAll = false;
        return (_service.As(Caller, Guid.NewGuid()), signup);
    }

    [HumansFact]
    public async Task Approve_PrivilegedAfterEeClose_Succeeds()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        shift.DayOffset = -1;
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        var reviewerId = Guid.NewGuid();
        _systemRoleService.HasActiveRoleAsync(reviewerId, RoleNames.Admin).Returns(true);
        _permissions.HoldsAsync(reviewerId, ShiftsPermissions.Manage, Arg.Any<Owner>(), Arg.Any<CancellationToken>()).Returns(true);
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).ApproveAsync(signup.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bail_FromConfirmed_SetsBailed(bool earlyEntry)
    {
        var (settings, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        if (earlyEntry)
        {
            shift.DayOffset = -1;
            Calendars[settings.Id].EarlyEntryClose = TestNow + Duration.FromDays(1);
        }
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();
        _permissions.HoldsAsync(userId, Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new IOException("Permission lookup unavailable")));

        var result = await _service.BailAsync(signup.Id, userId, "Can't make it");

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Bailed);
        Saved(result).StatusReason.Should().Be("Can't make it");
    }

    [HumansTheory]
    [InlineData(SignupStatus.Refused, "Shifts_Bail_NotActive")]
    [InlineData(SignupStatus.Cancelled, "Shifts_Bail_NotActive")]
    [InlineData(SignupStatus.NoShow, "Shifts_Bail_NotActive")]
    [InlineData(SignupStatus.Bailed, "Shifts_Bail_AlreadyBailed")]
    public async Task Bail_TerminalSignup_ReturnsLocalizedRefusalWithoutChangingHistory(
        SignupStatus status, string key)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, status);
        signup.StatusReason = "Previous decision";
        await SaveAllAsync();
        _localizer[key].Returns(new LocalizedString(key, "translated rejection"));

        var result = await _service.BailAsync(signup.Id, userId, "stale form");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("translated rejection");
        var stored = await ShiftsDb.ShiftSignups.FindAsync([signup.Id]);
        stored!.Status.Should().Be(status);
        stored.StatusReason.Should().Be("Previous decision");
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(1000)]
    [InlineData(1001)]
    public Task RefuseAsync_ReasonLimit_RejectsOnlyOverLimit(int length) =>
        AssertReasonLimitAsync(length, SignupStatus.Pending, SignupStatus.Refused, range: false, async call =>
        {
            var result = await _service.As(Caller, call.UserId).RefuseAsync(call.SignupId, call.Reason);
            return (result.Success, result.Error);
        });

    [HumansTheory]
    [InlineData(1000)]
    [InlineData(1001)]
    public Task BailAsync_ReasonLimit_RejectsOnlyOverLimit(int length) =>
        AssertReasonLimitAsync(length, SignupStatus.Confirmed, SignupStatus.Bailed, range: false, async call =>
        {
            var result = await _service.BailAsync(call.SignupId, call.UserId, call.Reason);
            return (result.Success, result.Error);
        });

    [HumansTheory]
    [InlineData(1000)]
    [InlineData(1001)]
    public Task RemoveSignupAsync_ReasonLimit_RejectsOnlyOverLimit(int length) =>
        AssertReasonLimitAsync(length, SignupStatus.Confirmed, SignupStatus.Cancelled, range: false, async call =>
        {
            var result = await _service.As(Caller, call.UserId).RemoveSignupAsync(call.SignupId, call.Reason);
            return (result.Success, result.Error);
        });

    [HumansTheory]
    [InlineData(1000)]
    [InlineData(1001)]
    public Task RefuseRangeAsync_ReasonLimit_RejectsOnlyOverLimit(int length) =>
        AssertReasonLimitAsync(length, SignupStatus.Pending, SignupStatus.Refused, range: true, async call =>
        {
            var result = await _service.As(Caller, call.UserId).RefuseRangeAsync(call.BlockId, call.Reason);
            return (result.Success, result.Error);
        });

    [HumansTheory]
    [InlineData(1000)]
    [InlineData(1001)]
    public Task BailRangeAsync_ReasonLimit_RejectsOnlyOverLimit(int length) =>
        AssertReasonLimitAsync(length, SignupStatus.Confirmed, SignupStatus.Bailed, range: true, async call =>
        {
            var result = await _service.As(Caller, call.UserId).BailRangeAsync(call.BlockId, call.Reason);
            return (result.ErrorKey is null, result.ErrorKey);
        });

    private sealed record StatusChangeCall(Guid UserId, Guid SignupId, Guid BlockId, string Reason);

    private async Task AssertReasonLimitAsync(
        int length, SignupStatus initialStatus, SignupStatus changedStatus, bool range,
        Func<StatusChangeCall, Task<(bool Success, string? Error)>> change)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, initialStatus);
        var signups = new List<ShiftSignup> { signup };
        var blockId = Guid.NewGuid();
        signup.SignupBlockId = blockId;
        if (range)
        {
            var second = SeedSignup(userId, SeedAllDayShift(rota, 1).Id, initialStatus);
            second.SignupBlockId = blockId;
            signups.Add(second);
        }
        await SaveAllAsync();
        var reason = new string('x', length);

        var (success, error) = await change(new StatusChangeCall(userId, signup.Id, blockId, reason));

        success.Should().Be(length <= 1000);
        var ids = signups.Select(s => s.Id).ToList();
        var stored = await ShiftsDb.ShiftSignups.AsNoTracking().Where(s => ids.Contains(s.Id)).ToListAsync();
        if (length > 1000)
        {
            error.Should().Be("Shifts_StatusReasonTooLong");
            stored.Should().AllSatisfy(s =>
            {
                s.Status.Should().Be(initialStatus);
                s.StatusReason.Should().BeNull();
            });
            AuditLog.ReceivedCalls().Should().BeEmpty();
            Notifier.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            stored.Should().AllSatisfy(s =>
            {
                s.Status.Should().Be(changedStatus);
                s.StatusReason.Should().Be(reason);
            });
            AuditLog.ReceivedCalls().Should().HaveCount(signups.Count);
            AuditLog.ReceivedCalls().Should().OnlyContain(call =>
                ((string)call.GetArguments()[3]!).Contains(reason, StringComparison.Ordinal));
        }
    }

    [HumansFact]
    public async Task Bail_OwnerApprovesTeam_OverridesEarlyEntryLock()
    {
        var (calendar, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.DayOffset = -1;
        Calendars[calendar.Id].EarlyEntryClose = TestNow;
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        CallerHoldsAll = false;
        _permissions.HoldsAsync(userId, ShiftsPermissions.Manage, TeamOwner.Of(rota.TeamId), Arg.Any<CancellationToken>()).Returns(true);
        await SaveAllAsync();

        var result = await _service.As(Caller, userId).BailAsync(signup.Id, null);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Bailed);
    }

    [HumansFact]
    public async Task BailRange_OwnerApprovesTeam_OverridesEarlyEntryLock()
    {
        var (calendar, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        Calendars[calendar.Id].EarlyEntryClose = TestNow;
        var userId = Guid.NewGuid();
        var block = Guid.NewGuid();
        foreach (var day in new[] { -3, -2 })
            SeedSignup(userId, SeedAllDayShift(rota, day).Id, SignupStatus.Confirmed).SignupBlockId = block;
        CallerHoldsAll = false;
        _permissions.HoldsAsync(userId, ShiftsPermissions.Manage, TeamOwner.Of(rota.TeamId), Arg.Any<CancellationToken>()).Returns(true);
        await SaveAllAsync();

        var result = await _service.As(Caller, userId).BailRangeAsync(block);

        result.ErrorKey.Should().BeNull();
        var saved = await ShiftsDb.ShiftSignups.Where(signup => signup.SignupBlockId == block).ToListAsync();
        saved.Should().HaveCount(2).And.OnlyContain(signup => signup.Status == SignupStatus.Bailed);
    }

    [HumansFact]
    public async Task Bail_NonPrivilegedAfterEeClose_ReturnsError()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        // Make this a build shift (day offset < 0)
        shift.DayOffset = -1;
        // Set EE close to the past
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.BailAsync(signup.Id, userId, null);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Bail_EarlyEntryClosed");
    }

    [HumansFact]
    public async Task ToggleDay_NoDietaryInfo_SignsUp()
    {
        // Dietary info is opt-in: a cantina-qualifying shift signs up with nothing on file.
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        var shift = SeedAllDayShift(rota, dayOffset: 1); // qualifies for cantina meal
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var outcome = await _service.ToggleDayAsync(userId, shift.Id, es.Id, privileged: false);

        outcome.SignedUp.Should().BeTrue();
        outcome.Result.Success.Should().BeTrue();
        outcome.SignupsAfter.Should().ContainSingle(s => s.ShiftId == shift.Id && s.Status == SignupStatus.Confirmed);
    }

    [HumansFact]
    public async Task ToggleDay_NonQualifyingShift_SignsUp()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var outcome = await _service.ToggleDayAsync(userId, shift.Id, es.Id, privileged: false);

        outcome.SignedUp.Should().BeTrue();
        outcome.Result.Success.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToggleDay_ExistingActiveSignup_Bails(bool visible)
    {
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.IsVisibleToVolunteers = visible;
        var shift = SeedAllDayShift(rota, dayOffset: 1); // qualifies for cantina meal
        var userId = Guid.NewGuid();
        SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var outcome = await _service.ToggleDayAsync(
            userId, shift.Id, es.Id, privileged: false);

        outcome.SignedUp.Should().BeFalse();
        outcome.Result.Success.Should().BeTrue();
        Saved(outcome.Result).Status.Should().Be(SignupStatus.Bailed);
    }

    [HumansFact]
    public async Task ToggleDay_Privileged_CanViewRestrictedIsTrue()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var outcome = await _service.ToggleDayAsync(
            userId, shift.Id, es.Id, privileged: true);

        outcome.CanViewRestricted.Should().BeTrue();
    }

    [HumansFact]
    public async Task ToggleDay_PlainVolunteer_CannotViewRestricted()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var outcome = await _service.ToggleDayAsync(
            userId, shift.Id, es.Id, privileged: false);

        outcome.CanViewRestricted.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Voluntell_InvalidPerson_DoesNotCreateSignup(bool range)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        if (range)
        {
            rota.Period = RotaPeriod.Build;
            SeedAllDayShift(rota, -3);
        }
        var targetId = Guid.NewGuid();
        _users.GetUserInfoAsync(targetId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>((UserInfo?)null));
        await SaveAllAsync();

        var result = range
            ? await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(targetId, rota.Id, -3, -3)
            : await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(targetId, shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_AccountCannotSignUp");
        (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Voluntell_MergeAlias_UsesSurvivorWithoutNewAdmissionRestriction(bool range)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        if (range)
        {
            rota.Period = RotaPeriod.Build;
            SeedAllDayShift(rota, -3);
        }
        var sourceId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        _users.GetUserInfoAsync(sourceId, Arg.Any<CancellationToken>()).Returns(
            UserFixtures.MakeUserInfo(survivorId) with { State = UserState.Bare });
        await SaveAllAsync();

        var result = range
            ? await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(sourceId, rota.Id, -3, -3)
            : await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(sourceId, shift.Id);

        result.Success.Should().BeTrue();
        var signup = await ShiftsDb.ShiftSignups.AsNoTracking().SingleAsync();
        signup.UserId.Should().Be(survivorId);
        signup.Status.Should().Be(SignupStatus.Confirmed);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Voluntell_NoManageOnTeam_IsDenied(bool signedIn)
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        await SaveAllAsync();
        CallerHoldsAll = false;
        var actor = Guid.NewGuid();
        Caller.AsUser(actor);
        _permissions.HoldsAsync(actor, ShiftsPermissions.Manage, TeamOwner.Of(Guid.NewGuid()),
            Arg.Any<CancellationToken>()).Returns(true);
        if (!signedIn) Caller.AsNobody();

        var write = () => _service.VoluntellAsync(Guid.NewGuid(), shift.Id);

        await write.Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task VoluntellRange_OtherTeamApproval_IsDenied()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Period = RotaPeriod.Build;
        await SaveAllAsync();
        CallerHoldsAll = false;
        Caller.AsUser(Guid.NewGuid());
        _permissions.HoldsAsync(Caller.UserId!.Value, ShiftsPermissions.Manage, TeamOwner.Of(Guid.NewGuid()),
            Arg.Any<CancellationToken>()).Returns(true);

        var write = () => _service.VoluntellRangeAsync(Guid.NewGuid(), rota.Id, -3, -1);

        await write.Should().ThrowAsync<AccessDeniedException>();
        (await ShiftsDb.ShiftSignups.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Voluntell_ApproverOnly_AssignsAsCaller()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var actor = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SaveAllAsync();
        Caller.AsUser(actor);
        CallerHoldsAll = false;
        _permissions.HoldsAsync(actor, ShiftsPermissions.Manage, TeamOwner.Of(rota.TeamId),
            Arg.Any<CancellationToken>()).Returns(true);

        var result = await _service.VoluntellAsync(target, shift.Id);

        result.Success.Should().BeTrue();
        Saved(result).EnrolledByUserId.Should().Be(actor);
        Saved(result).ReviewedByUserId.Should().Be(actor);
    }

    [HumansFact]
    public async Task SignupSeeding_NoCaller_RecordsSuppliedActor()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var actor = Guid.NewGuid();
        var pending = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync();
        Caller.AsNobody();
        var seeding = (IShiftSignupSeeding)_service;

        var result = await seeding.VoluntellAsync(Guid.NewGuid(), shift.Id, actor);
        await seeding.RefuseAsync(pending.Id, actor, "Demo");

        result.Success.Should().BeTrue();
        Saved(result).EnrolledByUserId.Should().Be(actor);
        (await ShiftsDb.ShiftSignups.AsNoTracking().SingleAsync(signup => signup.Id == pending.Id))
            .ReviewedByUserId.Should().Be(actor);
    }

    [HumansFact]
    public async Task Voluntell_CreatesConfirmedWithEnrolledFlag()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        _users.GetUserInfoAsync(volunteerId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(volunteerId) with { State = UserState.AdminSuspended });
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellAsync(volunteerId, shift.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);
        Saved(result).Enrolled.Should().BeTrue();
        Saved(result).EnrolledByUserId.Should().Be(enrollerId);
        Saved(result).ReviewedByUserId.Should().Be(enrollerId);
        Saved(result).ReviewedAt.Should().Be(Saved(result).CreatedAt);
        Saved(result).UpdatedAt.Should().Be(Saved(result).CreatedAt);
        Saved(result).SignupBlockId.Should().BeNull();
    }

    [HumansFact]
    public async Task VoluntellNotices_LongNameSingleDay_DispatchFullCopy()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Name = new string('x', 168) + "😀" + new string('x', 86);
        var volunteerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(volunteerId, shift.Id);

        result.Success.Should().BeTrue();
        var date = Calendars[rota.EventSettingsId].GateOpeningDate.PlusDays(shift.DayOffset).ToWeekdayDayMonth();
        AssertFullCopyNotices(rota.Name, $"You were assigned to {rota.Name} on {date}");
    }

    [HumansTheory]
    [InlineData(1, "1 shift")]
    [InlineData(2, "2 shifts")]
    public async Task VoluntellNotices_LongNameRange_DispatchFullCopy(int rangeCount, string shiftsText)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Name = new string('x', 168) + "😀" + new string('x', 86);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day < -3 + rangeCount; day++)
            SeedAllDayShift(rota, day);
        var volunteerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(volunteerId, rota.Id, -3, -3 + rangeCount - 1);

        result.Success.Should().BeTrue();
        AssertFullCopyNotices(rota.Name, $"You were assigned to {rota.Name} ({shiftsText})");
    }

    private void AssertFullCopyNotices(string rotaName, string assignedTitle)
    {
        var notices = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition)
            .Select(call => call.GetArguments()).ToList();
        notices.Should().NotBeEmpty();
        foreach (var args in notices)
        {
            if ((NotificationSourceDefinition)args[0]! == ShiftsNotificationSources.ShiftAssigned)
            {
                args[3].Should().Be(assignedTitle);
                args[5].Should().BeNull();
            }
            else
            {
                args[3].Should().Be($"Shift signup change: {rotaName}");
                ((string)args[5]!).Should().Contain(rotaName);
            }
        }
    }

    [HumansTheory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task VoluntellNotices_UseVolunteerLanguageWithLookupFailureFallback(int rangeCount, bool lookupFailure)
    {
        var range = rangeCount > 0;
        var (es, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        if (range)
        {
            rota.Period = RotaPeriod.Build;
            SeedAllDayShift(rota, -3);
            if (rangeCount > 1) SeedAllDayShift(rota, -2);
        }
        var volunteerId = Guid.NewGuid();
        _users.GetUserInfoAsync(volunteerId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(volunteerId) with { PreferredLanguage = "es" });
        if (lookupFailure)
            _users.GetUserInfoAsync(volunteerId, Arg.Any<CancellationToken>())
                // Identity validation succeeds; the later best-effort language lookup fails.
                .Returns(new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(volunteerId)),
                    ValueTask.FromException<UserInfo?>(new IOException("Language lookup unavailable")));
        await SaveAllAsync();

        var result = range
            ? await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(volunteerId, rota.Id, -3, -3 + rangeCount - 1)
            : await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(volunteerId, shift.Id);

        result.Success.Should().BeTrue();
        var args = Notifier.ReceivedCalls()
            .Where(call => call.GetArguments()[0] is NotificationSourceDefinition source && source == ShiftsNotificationSources.ShiftAssigned)
            .Single().GetArguments();
        ((IReadOnlyList<Guid>)args[4]!).Should().ContainSingle().Which.Should().Be(volunteerId);
        var culture = CultureInfo.GetCultureInfo(lookupFailure ? "en" : "es");
        var resources = new ResourceManager(typeof(ShiftsResource));
        string shiftDate;
        using (new CultureScope(culture.Name))
            shiftDate = Calendars[es.Id].GateOpeningDate.PlusDays(shift.DayOffset).ToWeekdayDayMonth();
        args[3].Should().Be(string.Format(culture,
            resources.GetString(range ? rangeCount == 1 ? "Shifts_Notification_AssignedRangeSingular" : "Shifts_Notification_AssignedRange"
                : "Shifts_Notification_AssignedDay", culture)!,
            rota.Name, range ? rangeCount : shiftDate));
        args[7].Should().Be(resources.GetString("Shifts_BrowseAvailable", culture));
    }

    [HumansFact]
    public async Task Voluntell_FutureShift_SendsAssignedNotification()
    {
        // Default scenario seeds shifts around gate opening 2026-07-01 → future vs TestNow (2026-06-15).
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellAsync(volunteerId, shift.Id);

        result.Success.Should().BeTrue();
        await AssertShiftAssignedSentAsync(Notifier, 1);
    }

    [HumansFact]
    public async Task Voluntell_PastShift_SendsNoAssignedNotice()
    {
        // Make the shift end in the past, mirroring MarkNoShow_AfterShiftEnd:
        // gate opening 2026-06-14, day 0, 08:00 +2h → ends 10:00 Madrid = 08:00 UTC < TestNow (12:00 UTC).
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 14);
        shift.DayOffset = 0;
        shift.StartTime = new LocalTime(8, 0);
        shift.Duration = Duration.FromHours(2);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellAsync(volunteerId, shift.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);

        // Volunteer-facing ShiftAssigned must NOT be sent for a past shift...
        await AssertShiftAssignedNotSentAsync(Notifier);

        // ...but the audit entry is still written.
        await AuditLog.Received().LogAsync(
            ShiftsAuditActions.ShiftSignupVoluntold, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), enrollerId,
            Arg.Any<Guid?>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task Voluntell_ShiftAtMaxVolunteers_ReturnsError()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        for (var i = 0; i < shift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(Guid.NewGuid(), shift.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_AtCapacity");
    }

    [HumansFact]
    public async Task Voluntell_OverlappingConfirmedSignup_ReturnsError()
    {
        var (_, rota, shift1) = SeedShiftScenario(SignupPolicy.Public);
        var shift2 = SeedShift(rota, dayOffset: 1, startHour: 10, durationHours: 4);
        var volunteerId = Guid.NewGuid();
        SeedSignup(volunteerId, shift1.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellAsync(volunteerId, shift2.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Time conflict");
        (await ShiftsDb.ShiftSignups.CountAsync(s => s.UserId == volunteerId))
            .Should().Be(1);
    }

    [HumansFact]
    public async Task MarkNoShow_BeforeShiftEnd_ReturnsError()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        // Gate opening 2026-06-15, day 0, 14:00 +4h ends 18:00 Madrid = 16:00 UTC, after TestNow (12:00 UTC).
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 15);
        shift.DayOffset = 0;
        shift.StartTime = new LocalTime(14, 0);

        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        var reviewerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).MarkNoShowAsync(signup.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("before the shift ends");
    }

    [HumansTheory(Timeout = 10000)]
    [InlineData(0, false)]
    [InlineData(-1, true)]
    public async Task MarkNoShow_AfterShiftEnd_SetsNoShow(int dayOffset, bool affectsEarlyEntry)
    {
        var (es, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        // Both the event-day and build-day shift finish before TestNow.
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 14);
        rota.Period = affectsEarlyEntry ? RotaPeriod.Build : RotaPeriod.Event;
        shift.DayOffset = dayOffset;
        shift.StartTime = new LocalTime(8, 0);
        shift.Duration = Duration.FromHours(2);

        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        var reviewerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).MarkNoShowAsync(signup.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.NoShow);
    }

    [HumansTheory]
    [InlineData(SignupStatus.NoShow)]
    [InlineData(SignupStatus.Bailed)]
    [InlineData(SignupStatus.Cancelled)]
    [InlineData(SignupStatus.Pending)]
    [InlineData(SignupStatus.Refused)]
    public async Task MarkNoShow_NotConfirmed_ReturnsErrorInsteadOfThrowing(SignupStatus status)
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        // Same past-ending shift as MarkNoShow_AfterShiftEnd_SetsNoShow, so the
        // shift-end guard passes and the status guard is the one under test.
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 14);
        shift.DayOffset = 0;
        shift.StartTime = new LocalTime(8, 0);
        shift.Duration = Duration.FromHours(2);

        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, status);
        var reviewerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, reviewerId).MarkNoShowAsync(signup.Id);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(status.ToString());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUpRange_OverlappingShifts_ConflictDayNotAdded(bool skipConflicts)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        SeedAllDayShift(rota, -3);
        SeedAllDayShift(rota, -2);
        SeedAllDayShift(rota, -2);
        SeedAllDayShift(rota, -1);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(userId, rota.Id, -3, -1,
            flags: skipConflicts ? ShiftSignupRequestFlags.SkipConflicts : ShiftSignupRequestFlags.None);

        var signups = await ShiftsDb.ShiftSignups.AsNoTracking()
            .Where(s => s.UserId == userId).Include(s => s.Shift)
            .ToListAsync();
        if (skipConflicts)
        {
            result.Success.Should().BeTrue();
            result.Warning.Should().Contain("Time conflict");
            signups.Select(s => s.Shift.DayOffset).Order().Should().Equal(-3, -1);
        }
        else
        {
            result.Success.Should().BeFalse();
            result.Error.Should().Contain("Time conflict");
            signups.Should().BeEmpty();
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApproveRange_OverlappingCommitments_ConfirmsWithWarning(bool overlapsWithinBlock)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Period = RotaPeriod.Build;
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        for (var day = -3; day <= -1; day++)
            SeedSignup(userId, SeedAllDayShift(rota, day).Id, SignupStatus.Pending).SignupBlockId = blockId;
        if (overlapsWithinBlock)
            SeedSignup(userId, SeedAllDayShift(rota, -2).Id, SignupStatus.Pending).SignupBlockId = blockId;
        else
        {
            var (_, otherRota, _) = SeedShiftScenario(SignupPolicy.Public);
            SeedSignup(userId, SeedAllDayShift(otherRota, -2).Id, SignupStatus.Confirmed);
        }
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).ApproveRangeAsync(blockId);

        result.Success.Should().BeTrue();
        result.Warning.Should().Contain("Time conflict");
        var block = await ShiftsDb.ShiftSignups.AsNoTracking()
            .Where(s => s.SignupBlockId == blockId).ToListAsync();
        block.Should().AllSatisfy(s => s.Status.Should().Be(SignupStatus.Confirmed));
    }

    [HumansFact]
    public async Task VoluntellRange_OverlappingSelectedShifts_SkipsTheConflictingDay()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        SeedAllDayShift(rota, -3);
        SeedAllDayShift(rota, -2);
        SeedAllDayShift(rota, -2);
        SeedAllDayShift(rota, -1);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(userId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        result.Warning.Should().Contain("Time conflict");
        var signups = await ShiftsDb.ShiftSignups.AsNoTracking()
            .Where(s => s.UserId == userId).Include(s => s.Shift)
            .ToListAsync();
        signups.Select(s => s.Shift.DayOffset).Order().Should().Equal(-3, -1);
        signups.Should().AllSatisfy(s => s.Status.Should().Be(SignupStatus.Confirmed));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUpRange_CreatesOneSignupPerDay(bool mergedAlias)
    {
        // Rota with 5 all-day shifts (days -5 to -1); the user picks days -3 to -1.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        for (var day = -5; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        var inputId = mergedAlias ? Guid.NewGuid() : userId;
        _users.GetUserInfoAsync(inputId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(userId) with { State = UserState.Active });
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(inputId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId)
            .ToListAsync();
        signups.Should().HaveCount(3);
        signups.Should().AllSatisfy(s => s.SignupBlockId.Should().NotBeNull());
        signups.Select(s => s.SignupBlockId).Distinct().Should().HaveCount(1);
    }

    [HumansTheory]
    [InlineData(SignupStatus.Confirmed)]
    [InlineData(SignupStatus.Pending)]
    public async Task SignUpRange_BlocksIfAnyDayOverlaps(SignupStatus status)
    {
        // The user already has an active signup on day -2.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        for (var day = -5; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        await SaveAllAsync();
        var dayMinus2Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == rota.Id && s.DayOffset == -2);
        SeedSignup(userId, dayMinus2Shift.Id, status);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(userId, rota.Id, -3, -1);

        // The duplicate-signup check catches this before the overlap check.
        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Already signed up");
    }

    [HumansTheory]
    [InlineData(SignupStatus.Confirmed)]
    [InlineData(SignupStatus.Pending)]
    public async Task SignUpRange_SkipConflicts_FiltersAlreadySignedUpDays(SignupStatus status)
    {
        // Rota with 3 all-day shifts; the user is already signed up to day -2 in the same rota.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var dayMinus2Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == rota.Id && s.DayOffset == -2);
        var existingSignup = SeedSignup(userId, dayMinus2Shift.Id, status);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(
            userId,
            rota.Id,
            -3,
            -1,
            flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeTrue();
        result.Warning.Should().NotBeNull();
        result.Warning.Should().Contain("Already signed up");

        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId)
            .ToListAsync();
        signups.Should().HaveCount(3); // 1 pre-existing + 2 new
        var newOffsets = signups
            .Where(s => s.Id != existingSignup.Id)
            .Join(ShiftsDb.Shifts, s => s.ShiftId, sh => sh.Id, (_, sh) => sh.DayOffset)
            .OrderBy(o => o)
            .ToList();
        newOffsets.Should().Equal(-3, -1);
    }

    [HumansFact]
    public async Task SignUpRange_SkipPlusCapacity_KeepsBothWarnings()
    {
        // Rota with 4 all-day shifts (days -4 to -1). The user is already signed up to
        // day -3 (skipConflicts case); day -2 is at capacity from others (capacity-warning case).
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        for (var day = -4; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var dayMinus3Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == rota.Id && s.DayOffset == -3);
        SeedSignup(userId, dayMinus3Shift.Id, SignupStatus.Confirmed);

        var dayMinus2Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == rota.Id && s.DayOffset == -2);
        // SeedAllDayShift sets MaxVolunteers = 5; fill day -2 with 5 distinct other users.
        for (var i = 0; i < dayMinus2Shift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), dayMinus2Shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(
            userId,
            rota.Id,
            -4,
            -1,
            flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeTrue();
        result.Warning.Should().NotBeNull();
        result.Warning.Should().Contain("Already signed up");
        result.Warning.Should().Contain("at capacity");

        var newSignups = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId && s.SignupBlockId != null)
            .Join(ShiftsDb.Shifts, s => s.ShiftId, sh => sh.Id, (_, sh) => sh.DayOffset)
            .OrderBy(o => o)
            .ToListAsync();
        newSignups.Should().Equal(-4, -1);
        await Notifier.DidNotReceive().SendAsync(
            ShiftsNotificationSources.ShiftSignupChange,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(c => c.Contains(coordinatorId)),
            Arg.Is<string?>(body => body != null && body.Contains("(2 shifts, confirmed).", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SignUpRange_SkipConflicts_FiltersTimeOverlappingDays()
    {
        // Build rota plus a separate Event rota with a 12:00-14:00 shift on day -2. The
        // all-day Build/Strike window is 08:00-18:00 (Shift.AllDayWindowStart/End).
        var (es, buildRota, _) = SeedShiftScenario(SignupPolicy.Public);
        buildRota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(buildRota, day);

        var otherRota = new Rota
        {
            Id = Guid.NewGuid(),
            Name = "Kitchen",
            EventSettingsId = es.Id,
            Period = RotaPeriod.Event,
            Policy = SignupPolicy.Public,
            TeamId = buildRota.TeamId,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        otherRota.EventSettings = es; // nav property for in-memory provider
        ShiftsDb.Rotas.Add(otherRota);

        var conflictingShift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = otherRota.Id,
            DayOffset = -2,
            StartTime = new LocalTime(12, 0),
            Duration = Duration.FromHours(2),
            MinVolunteers = 1,
            MaxVolunteers = 5,
            IsAllDay = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        conflictingShift.Rota = otherRota; // nav property for in-memory provider
        ShiftsDb.Shifts.Add(conflictingShift);

        var userId = Guid.NewGuid();
        SeedSignup(userId, conflictingShift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(
            userId,
            buildRota.Id,
            -3,
            -1,
            flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeTrue();
        result.Warning.Should().NotBeNull();
        result.Warning.Should().Contain("Time conflict");

        var newOffsets = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId && s.Shift.RotaId == buildRota.Id)
            .Join(ShiftsDb.Shifts, s => s.ShiftId, sh => sh.Id, (_, sh) => sh.DayOffset)
            .OrderBy(o => o)
            .ToListAsync();
        newOffsets.Should().Equal(-3, -1);
    }

    [HumansFact]
    public async Task SignUpRange_AllDaysConflict_FailsWithSummary()
    {
        // The user is already signed up to all three all-day shifts.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        var userId = Guid.NewGuid();
        var shifts = new List<Shift>();
        for (var day = -3; day <= -1; day++)
            shifts.Add(SeedAllDayShift(rota, day));
        await SaveAllAsync();

        foreach (var shift in shifts)
            SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(
            userId,
            rota.Id,
            -3,
            -1,
            flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error.Should().Contain("Nothing to add");

        var totalSignups = await ShiftsDb.ShiftSignups.CountAsync(s => s.UserId == userId);
        totalSignups.Should().Be(3); // only the 3 pre-existing
    }

    [HumansFact]
    public async Task SignUpRange_MixedConflicts_AddsFreeDays()
    {
        // Range -4..-1:
        //   day -4: free
        //   day -3: already signed up to this same Build rota
        //   day -2: cross-rota 12:00-14:00 conflict
        //   day -1: free
        var (es, buildRota, _) = SeedShiftScenario(SignupPolicy.Public);
        buildRota.Period = RotaPeriod.Build;
        for (var day = -4; day <= -1; day++)
            SeedAllDayShift(buildRota, day);

        var otherRota = new Rota
        {
            Id = Guid.NewGuid(),
            Name = "Kitchen",
            EventSettingsId = es.Id,
            Period = RotaPeriod.Event,
            Policy = SignupPolicy.Public,
            TeamId = buildRota.TeamId,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        otherRota.EventSettings = es;
        ShiftsDb.Rotas.Add(otherRota);

        var crossRotaShift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = otherRota.Id,
            DayOffset = -2,
            StartTime = new LocalTime(12, 0),
            Duration = Duration.FromHours(2),
            MinVolunteers = 1,
            MaxVolunteers = 5,
            IsAllDay = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        crossRotaShift.Rota = otherRota;
        ShiftsDb.Shifts.Add(crossRotaShift);

        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var dayMinus3Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == buildRota.Id && s.DayOffset == -3);
        SeedSignup(userId, dayMinus3Shift.Id, SignupStatus.Confirmed);  // already-signed-up case
        SeedSignup(userId, crossRotaShift.Id, SignupStatus.Confirmed);  // time-conflict case
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(
            userId,
            buildRota.Id,
            -4,
            -1,
            flags: ShiftSignupRequestFlags.SkipConflicts);

        result.Success.Should().BeTrue();
        result.Warning.Should().NotBeNull();
        result.Warning.Should().Contain("Already signed up");
        result.Warning.Should().Contain("Time conflict");

        var newOffsets = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId && s.Shift.RotaId == buildRota.Id && s.ShiftId != dayMinus3Shift.Id)
            .Join(ShiftsDb.Shifts, s => s.ShiftId, sh => sh.Id, (_, sh) => sh.DayOffset)
            .OrderBy(o => o)
            .ToListAsync();
        newOffsets.Should().Equal(-4, -1);
    }

    [HumansTheory]
    [InlineData(SignupStatus.Confirmed, false)]
    [InlineData(SignupStatus.Pending, false)]
    [InlineData(SignupStatus.Pending, true)]
    public async Task SignUpRange_TimeOverlap_OnlyConfirmedSignupsConflict(SignupStatus status, bool skipConflicts)
    {
        // Cross-rota time conflict on day -2 (same shape as the skipConflicts time-overlap test).
        var (es, buildRota, _) = SeedShiftScenario(SignupPolicy.Public);
        buildRota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(buildRota, day);

        var otherRota = new Rota
        {
            Id = Guid.NewGuid(),
            Name = "Kitchen",
            EventSettingsId = es.Id,
            Period = RotaPeriod.Event,
            Policy = SignupPolicy.Public,
            TeamId = buildRota.TeamId,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        otherRota.EventSettings = es;
        ShiftsDb.Rotas.Add(otherRota);

        var conflictingShift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = otherRota.Id,
            DayOffset = -2,
            StartTime = new LocalTime(12, 0),
            Duration = Duration.FromHours(2),
            MinVolunteers = 1,
            MaxVolunteers = 5,
            IsAllDay = false,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        conflictingShift.Rota = otherRota;
        ShiftsDb.Shifts.Add(conflictingShift);

        var userId = Guid.NewGuid();
        SeedSignup(userId, conflictingShift.Id, status);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(userId, buildRota.Id, -3, -1,
            flags: skipConflicts ? ShiftSignupRequestFlags.SkipConflicts : ShiftSignupRequestFlags.None);

        if (status == SignupStatus.Confirmed)
        {
            result.Success.Should().BeFalse();
            result.Error.Should().Contain("Time conflict");
        }
        else
        {
            result.Success.Should().BeTrue();
            result.Warning.Should().NotContain("Time conflict");
        }

        var newSignupCount = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == userId && s.Shift.RotaId == buildRota.Id)
            .CountAsync();
        newSignupCount.Should().Be(status == SignupStatus.Confirmed ? 0 : 3);
    }

    [HumansTheory]
    [InlineData(RotaPeriod.Build)]
    [InlineData(RotaPeriod.All)]
    public async Task SignUpRange_NonPrivilegedAfterEeClose_ReturnsError(RotaPeriod period)
    {
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = period;
        SeedAllDayShift(rota, dayOffset: -3);
        SeedAllDayShift(rota, dayOffset: -2);
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(userId, rota.Id, -3, -2);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Shifts_Signup_EarlyEntryClosed");
    }

    [HumansFact]
    public async Task SignUpRange_EventDaysAfterEeClose_Succeeds()
    {
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.All;
        SeedAllDayShift(rota, dayOffset: 1);
        SeedAllDayShift(rota, dayOffset: 2);
        Calendars[es.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(Guid.NewGuid(), rota.Id, 1, 2);

        result.Success.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(false, false, "Shifts_Bail_NotAuthorized")]
    [InlineData(true, false, "Shifts_BailRange_NotAuthorized")]
    [InlineData(false, true, "Shifts_Bail_EarlyEntryClosed")]
    [InlineData(true, true, "Shifts_Bail_EarlyEntryClosed")]
    public async Task Bail_RejectionsAreLocalizedWithoutMutatingSignups(
        bool range, bool earlyEntryClosed, string key)
    {
        var (settings, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.DayOffset = -1;
        if (earlyEntryClosed) Calendars[settings.Id].EarlyEntryClose = TestNow - Duration.FromHours(1);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        signup.SignupBlockId = Guid.NewGuid();
        await SaveAllAsync();
        _localizer[key].Returns(new LocalizedString(key, "translated rejection"));
        var actor = earlyEntryClosed ? userId : Guid.NewGuid();
        CallerHoldsAll = false;

        if (range)
        {
            var result = await _service.As(Caller, actor).BailRangeAsync(signup.SignupBlockId.Value);
            result.ErrorKey.Should().Be(key);
        }
        else
        {
            var result = await _service.BailAsync(signup.Id, actor, null);
            result.Success.Should().BeFalse();
            result.Error.Should().Be("translated rejection");
        }
        (await ShiftsDb.ShiftSignups.FindAsync([signup.Id]))!
            .Status.Should().Be(SignupStatus.Confirmed);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task BailRange_MissingCalendarReturnsAKeyWithoutMutatingSignups()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        signup.SignupBlockId = Guid.NewGuid();
        await SaveAllAsync();

        var settings = Substitute.For<Humans.Settings.Contracts.ISettingsService>();
        var serviceProvider = new ServiceLocatorBuilder()
            .With(_teamService).With(_teamService)
            .With(_systemRoleService).With(_users).Build();
        var service = new ShiftSignupService(
            _repo, Substitute.For<IVolunteerTrackingRepository>(), new EventCalendarResolver(settings, Substitute.For<IShiftManagementRepository>()),
            AuditLog, Notifier, serviceProvider, Clock, NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);

        var result = await service.As(Caller, userId).BailRangeAsync(signup.SignupBlockId.Value);

        result.ErrorKey.Should().Be("Shifts_EventCalendarNotConfigured");
        signup.Status.Should().Be(SignupStatus.Confirmed);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task BailRange_BailsAllSignupsInBlock()
    {
        // The user is signed up for days -3 to -1 under one SignupBlockId.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        rota.Period = RotaPeriod.Build;
        var shifts = new List<Shift>();
        for (var day = -3; day <= -1; day++)
            shifts.Add(SeedAllDayShift(rota, day));
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        foreach (var shift in shifts)
        {
            var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
            signup.SignupBlockId = blockId;
        }
        await SaveAllAsync();
        _permissions.HoldsAsync(userId, Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new IOException("Permission lookup unavailable")));

        await _service.As(Caller, userId).BailRangeAsync(blockId);

        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.SignupBlockId == blockId)
            .ToListAsync();
        signups.Should().HaveCount(3);
        signups.Should().AllSatisfy(s => s.Status.Should().Be(SignupStatus.Bailed));
    }

    [HumansFact]
    public async Task ApproveRange_ConfirmsAllPendingSignupsInBlock()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var shifts = new List<Shift> { SeedAllDayShift(rota, 1), SeedAllDayShift(rota, 2) };
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        foreach (var shift in shifts)
        {
            var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
            signup.SignupBlockId = blockId;
        }
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).ApproveRangeAsync(blockId);

        result.Success.Should().BeTrue();
        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.SignupBlockId == blockId)
            .ToListAsync();
        signups.Should().HaveCount(2);
        signups.Should().AllSatisfy(s => s.Status.Should().Be(SignupStatus.Confirmed));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApproveRange_AutoRefusesPendingOnShiftFilledSinceRequest(bool allAtCapacity)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var filledShift = SeedAllDayShift(rota, 1);
        var freeShift = SeedAllDayShift(rota, 2);
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        for (var i = 0; i < filledShift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), filledShift.Id, SignupStatus.Confirmed);
        if (allAtCapacity)
        {
            for (var i = 0; i < freeShift.MaxVolunteers; i++)
                SeedSignup(Guid.NewGuid(), freeShift.Id, SignupStatus.Confirmed);
        }
        var filledPending = SeedSignup(userId, filledShift.Id, SignupStatus.Pending);
        filledPending.SignupBlockId = blockId;
        var freePending = SeedSignup(userId, freeShift.Id, SignupStatus.Pending);
        freePending.SignupBlockId = blockId;
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).ApproveRangeAsync(blockId);

        result.Success.Should().Be(!allAtCapacity);
        if (allAtCapacity)
            result.Error.Should().Be("Cannot approve: all shifts in this range are at capacity, so the requests were refused.");
        else
            result.Warning.Should().Contain("capacity");
        (await ShiftsDb.ShiftSignups.SingleAsync(s => s.Id == freePending.Id))
            .Status.Should().Be(allAtCapacity ? SignupStatus.Refused : SignupStatus.Confirmed);
        (await ShiftsDb.ShiftSignups.SingleAsync(s => s.Id == filledPending.Id))
            .Status.Should().Be(SignupStatus.Refused);
    }

    [HumansFact]
    public async Task RefuseRangeAsync_RefusesAllPendingSignupsInBlock()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var shifts = new List<Shift> { SeedAllDayShift(rota, 1), SeedAllDayShift(rota, 2) };
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        foreach (var shift in shifts)
        {
            var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
            signup.SignupBlockId = blockId;
        }
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).RefuseRangeAsync(blockId, "no longer needed");

        result.Success.Should().BeTrue();
        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.SignupBlockId == blockId)
            .ToListAsync();
        signups.Should().HaveCount(2);
        signups.Should().AllSatisfy(s => s.Status.Should().Be(SignupStatus.Refused));
    }

    [HumansFact]
    public async Task VoluntellRange_CreatesConfirmedSignupsAcrossDateRange()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        _users.GetUserInfoAsync(volunteerId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(volunteerId) with { State = UserState.AdminSuspended });
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellRangeAsync(volunteerId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        var signups = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == volunteerId)
            .ToListAsync();
        signups.Should().HaveCount(3);
        signups.Should().AllSatisfy(s =>
        {
            s.Status.Should().Be(SignupStatus.Confirmed);
            s.Enrolled.Should().BeTrue();
            s.EnrolledByUserId.Should().Be(enrollerId);
            s.SignupBlockId.Should().NotBeNull();
        });
        signups.Select(s => s.SignupBlockId).Distinct().Should().HaveCount(1);
    }

    [HumansFact]
    public async Task VoluntellRange_SkipsShiftsWhereUserAlreadySignedUp()
    {
        // The user is already signed up on day -2 of the three all-day shifts.
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        await SaveAllAsync();

        // Pre-existing signup on day -2
        var dayMinus2Shift = await ShiftsDb.Shifts
            .FirstAsync(s => s.RotaId == rota.Id && s.DayOffset == -2);
        SeedSignup(volunteerId, dayMinus2Shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellRangeAsync(volunteerId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        var newSignups = await ShiftsDb.ShiftSignups
            .Where(s => s.UserId == volunteerId && s.Enrolled)
            .ToListAsync();
        newSignups.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task VoluntellRange_ReturnsError_WhenRotaNotFound()
    {
        const string key = "Shifts_Signup_RotaNotFound";
        _localizer[key].Returns(new LocalizedString(key, "translated missing rota"));
        var result = await _service.As(Caller, Guid.NewGuid()).VoluntellRangeAsync(Guid.NewGuid(), Guid.NewGuid(), -3, -1);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("translated missing rota");
    }

    [HumansFact]
    public async Task VoluntellRange_AllPast_SuppressesAssignedNotification()
    {
        // gate opening 2026-06-14 → build days -3..-1 = 2026-06-11..13, all-day windows end
        // 18:00 Madrid = 16:00 UTC, all before TestNow (2026-06-15 12:00 UTC) → all past.
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 14);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellRangeAsync(volunteerId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        await AssertShiftAssignedNotSentAsync(Notifier);
    }

    [HumansFact]
    public async Task VoluntellRange_PastPlusFuture_SendsAssignedNotice()
    {
        // gate opening 2026-06-16 → days -3..-1 = 2026-06-13,14,15. Day -1 (2026-06-15) all-day
        // window ends 18:00 Madrid = 16:00 UTC > TestNow (12:00 UTC) → future present in range.
        var (es, rota, _) = SeedShiftScenario(SignupPolicy.Public);
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 16);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var volunteerId = Guid.NewGuid();
        var enrollerId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.As(Caller, enrollerId).VoluntellRangeAsync(volunteerId, rota.Id, -3, -1);

        result.Success.Should().BeTrue();
        await AssertShiftAssignedSentAsync(Notifier, 1);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUp_PublicPolicy_WritesShiftSignupCreatedAudit(bool suppliedActor)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var actorId = suppliedActor ? Guid.NewGuid() : (Guid?)null;
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id, actorId);

        result.Success.Should().BeTrue();
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftSignupCreated, nameof(ShiftSignup), Saved(result).Id,
            Arg.Is<string>(s => s.Contains("(confirmed)")),
            actorId ?? userId,
            userId, nameof(User));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUp_RequireApprovalPolicy_WritesShiftSignupCreatedAudit(bool suppliedActor)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var userId = Guid.NewGuid();
        var actorId = suppliedActor ? Guid.NewGuid() : (Guid?)null;
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id, actorId);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Pending);
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftSignupCreated, nameof(ShiftSignup), Saved(result).Id,
            Arg.Is<string>(s => s.Contains("(pending)")),
            actorId ?? userId,
            userId, nameof(User));
    }

    [HumansFact]
    public async Task SignUp_WritesEnglishAuditDate_RegardlessOfUiCulture()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        SignupResult result;
        using (new CultureScope("es"))
            result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeTrue();
        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftSignupCreated, nameof(ShiftSignup), Saved(result).Id,
            Arg.Is<string>(s => s.Contains("on Thu Jul 2 (confirmed)")),
            userId,
            userId, nameof(User));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUpRange_RequireApproval_AuditsEachSignup(bool suppliedActor)
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        rota.Period = RotaPeriod.Build;
        for (var day = -3; day <= -1; day++)
            SeedAllDayShift(rota, day);
        var userId = Guid.NewGuid();
        var actorId = suppliedActor ? Guid.NewGuid() : (Guid?)null;
        await SaveAllAsync();

        var result = await _service.SignUpRangeAsync(userId, rota.Id, -3, -1, actorId);

        result.Success.Should().BeTrue();
        await AuditLog.Received(3).LogAsync(
            ShiftsAuditActions.ShiftSignupCreated, nameof(ShiftSignup), Arg.Any<Guid>(),
            Arg.Is<string>(s => s.Contains("(range, pending)")),
            actorId ?? userId,
            userId, nameof(User));
    }

    [HumansFact]
    public async Task SignUp_PublicPolicy_DoesNotDispatchRoutineNotice()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        var userId = Guid.NewGuid();
        await SaveAllAsync();

        var result = await _service.SignUpAsync(userId, shift.Id);

        result.Success.Should().BeTrue();
        await AssertNoShiftSignupChangeAsync(coordinatorId);
    }

    [HumansFact]
    public async Task Approve_DoesNotDispatchRoutineNotice()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).ApproveAsync(signup.Id);

        result.Success.Should().BeTrue();
        await AssertNoShiftSignupChangeAsync(coordinatorId);
    }

    [HumansFact]
    public async Task Refuse_DoesNotDispatchRoutineNotice()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).RefuseAsync(signup.Id, "not needed");

        result.Success.Should().BeTrue();
        await AssertNoShiftSignupChangeAsync(coordinatorId);
    }

    [HumansFact]
    public async Task Approve_PendingSignup_NotifiesVolunteer()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
        await SaveAllAsync(TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).ApproveAsync(signup.Id);

        await AssertReviewNoticeSentAsync(userId, body: null);
        var title = (string)Notifier.ReceivedCalls()
            .Single(call => call.GetArguments()[0] is NotificationSourceDefinition source && source == ShiftsNotificationSources.ShiftSignupReviewed)
            .GetArguments()[3]!;
        title.Should().Be($"Your signup for {shift.Rota.Name} on {Calendars[shift.Rota.EventSettingsId].GateOpeningDate.PlusDays(shift.DayOffset).ToWeekdayDayMonth()} was approved");
    }

    [HumansFact]
    public async Task Refuse_WithReason_NotifiesVolunteerWithReason()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
        await SaveAllAsync(TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).RefuseAsync(signup.Id, "not needed");

        await AssertReviewNoticeSentAsync(userId, "not needed");
    }

    [HumansFact]
    public async Task ApproveRange_AllAtCapacity_NotifiesVolunteerOfRefusal()
    {
        var (_, rota, _) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var shift = SeedAllDayShift(rota, 1);
        for (var i = 0; i < shift.MaxVolunteers; i++)
            SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        var userId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        SeedSignup(userId, shift.Id, SignupStatus.Pending).SignupBlockId = blockId;
        await SaveAllAsync(TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).ApproveRangeAsync(blockId);

        await AssertReviewNoticeSentAsync(userId,
            new ResourceManager(typeof(ShiftsResource)).GetString("Shifts_Notification_RefusedFull", CultureInfo.GetCultureInfo("en")));
    }

    [HumansFact]
    public async Task Approve_PastShift_SendsNoReviewNotice()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        Calendars[es.Id].GateOpeningDate = new LocalDate(2026, 6, 14);
        shift.DayOffset = 0;
        shift.StartTime = new LocalTime(8, 0);
        shift.Duration = Duration.FromHours(2);
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Pending);
        await SaveAllAsync(TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).ApproveAsync(signup.Id);

        await AssertNoReviewNoticeSentAsync();
    }

    [HumansFact]
    public async Task Approve_OwnSignup_SendsNoReviewNotice()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.RequireApproval);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Pending);
        await SaveAllAsync(TestContext.Current.CancellationToken);

        await _service.As(Caller, userId).ApproveAsync(signup.Id);

        await AssertNoReviewNoticeSentAsync();
    }

    [HumansFact]
    public async Task Bail_DoesNotDispatchRoutineNotice()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.BailAsync(signup.Id, userId, null);

        result.Success.Should().BeTrue();
        await AssertNoShiftSignupChangeAsync(coordinatorId);
    }

    [HumansFact]
    public async Task Remove_DoesNotDispatchRoutineNotice()
    {
        var (_, rota, shift) = SeedShiftScenario(SignupPolicy.Public);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        var signup = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).RemoveSignupAsync(signup.Id, null);

        result.Success.Should().BeTrue();
        await AssertNoShiftSignupChangeAsync(coordinatorId);
    }

    private Task AssertReviewNoticeSentAsync(Guid volunteerId, string? body) =>
        Notifier.Received(1).SendAsync(
            ShiftsNotificationSources.ShiftSignupReviewed,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.SequenceEqual(new[] { volunteerId })),
            body, "/Shifts/Mine", Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    private Task AssertNoReviewNoticeSentAsync() =>
        Notifier.DidNotReceive().SendAsync(
            ShiftsNotificationSources.ShiftSignupReviewed,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    private Task AssertNoShiftSignupChangeAsync(Guid coordinatorId) =>
        Notifier.DidNotReceive().SendAsync(
            ShiftsNotificationSources.ShiftSignupChange,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(c => c.Contains(coordinatorId)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    private static TeamInfo BuildTeamInfoWithCoordinator(Guid teamId, Guid coordinatorUserId) =>
        new(
            teamId, "Team", null, "team",
            IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
            RequiresApproval: false, IsPublicPage: false, IsHidden: false,
            IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
            Members:
            [
                new(Guid.NewGuid(), coordinatorUserId, string.Empty, null, TeamMemberRole.Coordinator,
                    Instant.MinValue),
            ]);

    [HumansFact]
    public async Task SignUp_DashboardShowsNewSlotImmediately()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var before = await _shiftMgmt.GetDashboardOverviewAsync(es.Id);
        before.FilledSlots.Should().Be(1);

        var result = await _service.SignUpAsync(Guid.NewGuid(), shift.Id);
        result.Success.Should().BeTrue();

        var after = await _shiftMgmt.GetDashboardOverviewAsync(es.Id);
        after.FilledSlots.Should().Be(2);
    }

    [HumansFact]
    public async Task Bail_DashboardShowsFreedSlotImmediately()
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var userId = Guid.NewGuid();
        var signup = SeedSignup(userId, shift.Id, SignupStatus.Confirmed);
        SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync(TestContext.Current.CancellationToken);

        var before = await _shiftMgmt.GetDashboardOverviewAsync(es.Id);
        before.FilledSlots.Should().Be(2);

        var result = await _service.BailAsync(signup.Id, userId, null);
        result.Success.Should().BeTrue();

        var after = await _shiftMgmt.GetDashboardOverviewAsync(es.Id);
        after.FilledSlots.Should().Be(1);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignupLifecycleMutation_RefreshesWarmDashboard(bool merging)
    {
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        SeedSignup(source, shift.Id, SignupStatus.Confirmed);
        if (merging) SeedSignup(target, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>());
        (await _shiftMgmt.GetDashboardOverviewAsync(es.Id)).FilledSlots.Should().Be(merging ? 2 : 1);

        if (merging)
            await _service.ReassignAsync(source, target, Guid.NewGuid(), TestNow, CancellationToken.None);
        else
            await _service.CancelActiveSignupsForUserAsync(source, "Account deletion");

        (await _shiftMgmt.GetDashboardOverviewAsync(es.Id)).FilledSlots.Should().Be(merging ? 1 : 0);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnershipProbe_Signup_FoundWithItsTeam(bool block)
    {
        var teamId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        var signup = new ShiftAdminSignup(Guid.NewGuid(), Guid.NewGuid(), blockId, SignupStatus.Pending, default);
        var rota = new RotaInfo(Guid.NewGuid(), Guid.NewGuid(), teamId, "Gate", null, null,
            ShiftPriority.Normal, SignupPolicy.Public, RotaPeriod.Event, true, []);
        var shift = new ShiftInfo(Guid.NewGuid(), rota.Id, null, 0, new LocalTime(10, 0), 4, 1, 2, false, false, false);
        var rows = Substitute.For<IShiftRotaRows>();
        rows.GetRotaRowsAsync(null, Arg.Any<CancellationToken>())
            .Returns([new ShiftAdminRota(rota, [new ShiftAdminShift(shift, [signup])])]);
        var service = new ShiftSignupService(Substitute.For<IShiftManagementRepository>(),
            Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(), AuditLog, Notifier, new ServiceLocatorBuilder().With(rows).Build(), Clock, NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);
        var scope = block ? ShiftSignupTeamProbeScope.SignupBlock : ShiftSignupTeamProbeScope.Signup;

        var probe = await service.GetTeamProbeAsync(block ? blockId : signup.Id, scope);

        probe.Should().Be(new ShiftSignupTeamProbe(teamId));
        (await service.GetTeamProbeAsync(Guid.NewGuid(), scope)).Should().BeNull();
    }

    [HumansFact]
    public async Task Reassign_WhenSourceHasSignups_WritesShiftSignupReassignedOnce()
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var actorUserId = Guid.NewGuid();
        SeedSignup(sourceUserId, shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        await _service.ReassignAsync(sourceUserId, targetUserId, actorUserId, TestNow, CancellationToken.None);

        await AuditLog.Received(1).LogAsync(
            ShiftsAuditActions.ShiftSignupReassigned, nameof(User), targetUserId,
            Arg.Is<string>(s => s.Contains("Reassigned 1")),
            actorUserId,
            targetUserId, nameof(User));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reassign_MovesActorReferences(bool ownsDuplicateSignup)
    {
        var (_, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var otherActor = Guid.NewGuid();
        var enrolled = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        enrolled.EnrolledByUserId = source;
        enrolled.ReviewedByUserId = otherActor;
        var reviewed = SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.NoShow);
        reviewed.EnrolledByUserId = otherActor;
        reviewed.ReviewedByUserId = source;
        reviewed.ReviewedAt = TestNow - Duration.FromHours(2);
        reviewed.StatusReason = "Absent";
        var survivor = SeedSignup(target, shift.Id, SignupStatus.Confirmed);
        survivor.EnrolledByUserId = otherActor;
        var duplicate = ownsDuplicateSignup ? SeedSignup(source, shift.Id, SignupStatus.Pending) : null;
        await SaveAllAsync();
        var management = Substitute.For<IShiftManagement>();
        var service = new ShiftSignupService(_repo, Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(), AuditLog, Notifier, new ServiceLocatorBuilder().Build(), Clock, NullLogger<ShiftSignupService>.Instance, _users, TestShiftsCaller.Create(Caller, _permissions, () => CallerHoldsAll), _permissions, _localizer);
        var mergedAt = TestNow + Duration.FromHours(1);
        var actor = Guid.NewGuid();

        await service.ReassignAsync(source, target, actor, mergedAt, CancellationToken.None);
        await service.ReassignAsync(source, target, actor, mergedAt, CancellationToken.None);

        var rows = await ShiftsDb.ShiftSignups.AsNoTracking().ToDictionaryAsync(x => x.Id);
        rows[enrolled.Id].UserId.Should().Be(enrolled.UserId);
        rows[enrolled.Id].EnrolledByUserId.Should().Be(target);
        rows[enrolled.Id].ReviewedByUserId.Should().Be(otherActor);
        rows[enrolled.Id].UpdatedAt.Should().Be(mergedAt);
        rows[reviewed.Id].EnrolledByUserId.Should().Be(otherActor);
        rows[reviewed.Id].ReviewedByUserId.Should().Be(target);
        rows[reviewed.Id].ReviewedAt.Should().Be(TestNow - Duration.FromHours(2));
        rows[reviewed.Id].Status.Should().Be(SignupStatus.NoShow);
        rows[reviewed.Id].StatusReason.Should().Be("Absent");
        rows[survivor.Id].EnrolledByUserId.Should().Be(otherActor);
        if (duplicate is not null) rows.Should().NotContainKey(duplicate.Id);
        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftSignupReassigned, nameof(User), target,
            Arg.Is<string>(text => text.Contains(ownsDuplicateSignup ? "Reassigned 3" : "Reassigned 2")),
            actor, target, nameof(User));
    }

    [HumansFact]
    public async Task Reassign_WhenSourceHasNoSignups_DoesNotWriteAudit()
    {
        SeedShiftScenario(SignupPolicy.Public);
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var actorUserId = Guid.NewGuid();
        await SaveAllAsync();

        await _service.ReassignAsync(sourceUserId, targetUserId, actorUserId, TestNow, CancellationToken.None);

        await AuditLog.DidNotReceive().LogAsync(
            ShiftsAuditActions.ShiftSignupReassigned, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignUp_EarlyEntryCapacityWarning_StillConfirms(bool filledCapacity)
    {
        using var culture = new CultureScope(CultureCatalog.DefaultCultureCode);
        LocalizeSignupMessages();
        var (es, _, shift) = SeedShiftScenario(SignupPolicy.Public);
        shift.DayOffset = -1;
        Calendars[es.Id].EarlyEntryCapacity = new Dictionary<int, int> { [-1] = filledCapacity ? 1 : 0 };
        if (filledCapacity)
            SeedSignup(Guid.NewGuid(), shift.Id, SignupStatus.Confirmed);
        await SaveAllAsync();

        var result = await _service.SignUpAsync(Guid.NewGuid(), shift.Id);

        result.Success.Should().BeTrue();
        Saved(result).Status.Should().Be(SignupStatus.Confirmed);
        var resources = new ResourceManager(typeof(ShiftsResource));
        result.Warning.Should().Be(string.Format(CultureInfo.CurrentUICulture,
            resources.GetString("Shifts_Signup_RangeEarlyEntryCapacityDays", CultureInfo.CurrentUICulture)!,
            Calendars[es.Id].GateOpeningDate.PlusDays(-1).ToWeekdayDayMonth()));
    }

    private void LocalizeSignupMessages()
    {
        var resources = new ResourceManager(typeof(ShiftsResource));
        var culture = CultureInfo.CurrentUICulture;
        foreach (var key in new[] { "Shifts_Signup_TimeConflict", "Shifts_Signup_UnknownTeam", "Shifts_Signup_RangeEarlyEntryCapacityDays" })
        {
            _localizer[key].Returns(new LocalizedString(key, resources.GetString(key, culture)!));
            _localizer[key, Arg.Any<object[]>()].Returns(call => new LocalizedString(key,
                string.Format(culture, resources.GetString(key, culture)!, call.Arg<object[]>())));
        }
    }

    [HumansFact]
    public async Task GetByUserAsync_ResolvesEachSignupAgainstItsOwnEvent()
    {
        // Same DayOffset + StartTime in two events in different time zones: the
        // instants can only differ if each row is resolved against its own calendar.
        var (_, madridRota, madridShift) = SeedShiftScenario(SignupPolicy.Public);
        var (aucklandEs, aucklandRota, _) = SeedShiftScenario(SignupPolicy.Public);
        Calendars[aucklandEs.Id].IsActive = false;
        Calendars[aucklandEs.Id].TimeZoneId = "Pacific/Auckland";
        Calendars[aucklandEs.Id].GateOpeningDate = new LocalDate(2025, 1, 15);
        aucklandRota.Name = "Southern Rota";
        var aucklandShift = SeedShift(aucklandRota, dayOffset: 1, startHour: 10, durationHours: 4);
        var userId = Guid.NewGuid();
        SeedSignup(userId, madridShift.Id, SignupStatus.Confirmed);
        SeedSignup(userId, aucklandShift.Id, SignupStatus.Pending);
        await SaveAllAsync();

        var rows = await _service.GetByUserAsync(userId);

        rows.Should().HaveCount(2);
        var madrid = rows.Single(r => r.ShiftId == madridShift.Id);
        madrid.RotaName.Should().Be(madridRota.Name);
        madrid.Status.Should().Be(SignupStatus.Confirmed);
        // 2026-07-02 10:00 Europe/Madrid = 08:00Z
        madrid.AbsoluteStart.Should().Be(Instant.FromUtc(2026, 7, 2, 8, 0));
        var auckland = rows.Single(r => r.ShiftId == aucklandShift.Id);
        auckland.RotaName.Should().Be("Southern Rota");
        auckland.EventSettingsId.Should().Be(aucklandEs.Id);
        // 2025-01-16 10:00 Pacific/Auckland = 2025-01-15 21:00Z
        auckland.AbsoluteStart.Should().Be(Instant.FromUtc(2025, 1, 15, 21, 0));
    }

    private (EventSettings es, Rota rota, Shift shift) SeedShiftScenario(SignupPolicy policy)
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
            Policy = policy,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.Rotas.Add(rota);

        // Set navigation properties for in-memory provider
        rota.EventSettings = es;

        var shift = SeedShift(rota, dayOffset: 1, startHour: 10, durationHours: 4);
        return (es, rota, shift);
    }

    private Shift SeedShift(Rota rota, int dayOffset, int startHour, double durationHours)
    {
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = dayOffset,
            StartTime = new LocalTime(startHour, 0),
            Duration = Duration.FromHours(durationHours),
            MinVolunteers = 2,
            MaxVolunteers = 5,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        shift.Rota = rota;
        ShiftsDb.Shifts.Add(shift);
        return shift;
    }

    private Shift SeedAllDayShift(Rota rota, int dayOffset)
    {
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = dayOffset,
            IsAllDay = true,
            // StartTime/Duration are don't-care for IsAllDay rows; store midnight/24h sentinel.
            StartTime = LocalTime.Midnight,
            Duration = Duration.FromHours(24),
            MinVolunteers = 2,
            MaxVolunteers = 5,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        shift.Rota = rota;
        ShiftsDb.Shifts.Add(shift);
        return shift;
    }

    private ShiftSignup SeedSignup(Guid userId, Guid shiftId, SignupStatus status)
    {
        var signup = new ShiftSignup
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShiftId = shiftId,
            Status = status,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        ShiftsDb.ShiftSignups.Add(signup);
        return signup;
    }

    private static Task AssertShiftAssignedSentAsync(INotificationEmitter n, int times) =>
        n.Received(times).SendAsync(
            ShiftsNotificationSources.ShiftAssigned,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    private static Task AssertShiftAssignedNotSentAsync(INotificationEmitter n) =>
        n.DidNotReceive().SendAsync(
            ShiftsNotificationSources.ShiftAssigned,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    /// <summary>The persisted row a <see cref="SignupResult"/> refers to; the result carries only its id.</summary>
    private ShiftSignup Saved(SignupResult result) =>
        ShiftsDb.ShiftSignups.Single(s => s.Id == result.SignupId!.Value);

}
