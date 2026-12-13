using Humans.Base.Helpers;
using Humans.Base.Interfaces;
using Xunit;
using System.Text.Json;
using Humans.Notifications.Contracts;
using AwesomeAssertions;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Humans.Base.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Humans.Google.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;
using Humans.Audit.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

namespace Humans.Camps.Tests.Services;

public sealed class CampServiceTests : CampsTestHarness
{

    public enum CanonicalNotice { SeasonClosure, Approved, Rejected }

    [HumansTheory]
    [InlineData(CanonicalNotice.SeasonClosure)]
    [InlineData(CanonicalNotice.Approved)]
    [InlineData(CanonicalNotice.Rejected)]
    public async Task CanonicalNoticeRecipients_CampMembership(CanonicalNotice notice)
    {
        var source = Guid.NewGuid();
        var live = Guid.NewGuid();
        var other = Guid.NewGuid();
        var repo = Substitute.For<ICampRepository>();
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "camp" };
        repo.GetByIdAsync(camp.Id, Arg.Any<CancellationToken>()).Returns(camp);
        repo.GetPendingRequesterIdsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { source, live, other });
        foreach (var id in new[] { source, live, other })
            _userService.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(
                UserInfo.Create(new User { Id = id == source ? live : id, PreferredLanguage = "es" }, [], [], null));
        var notices = new CampService(repo, AuditLog, Substitute.For<ISystemTeamSync>(), _fileStorage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService), new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService, CampCaller, Clock,
            NullLogger<CampService>.Instance);

        if (notice == CanonicalNotice.SeasonClosure)
            await notices.NotifyPendingRequestersOfSeasonClosureAsync(Guid.NewGuid(), camp.Id, 2026);
        else
            await notices.NotifyDecisionAsync(camp.Id, Guid.NewGuid(), source, Guid.NewGuid(), notice == CanonicalNotice.Approved);

        var recipients = Notifier.ReceivedCalls().SelectMany(call => (IReadOnlyList<Guid>)call.GetArguments()[4]!).ToList();
        recipients.Should().BeEquivalentTo(notice == CanonicalNotice.SeasonClosure ? new[] { live, other } : [live]);
    }

    private static readonly Guid TestActorId = Guid.NewGuid();
    private static readonly EventSettingsInfo Event2025 = BurnFixtures.Burn(eventName: "Nowhere 2025", year: 2025);
    private static readonly EventSettingsInfo Event2026 = BurnFixtures.Burn(eventName: "Nowhere 2026", year: 2026);
    private static readonly EventSettingsInfo Event2027 = BurnFixtures.Burn(eventName: "Nowhere 2027", year: 2027);
    private readonly CampService _service;
    private readonly InMemoryFileStorage _fileStorage;
    private readonly ICampRoleAssignment _campRoleService;
    private readonly ICampDeletionListener _deletionListener;
    private readonly ISettingsService _settingsService;
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly ITicketService _tickets = Substitute.For<ITicketService>();

    public CampServiceTests()
        : base(Instant.FromUtc(2026, 3, 13, 12, 0))
    {
        _fileStorage = new InMemoryFileStorage();

        var repo = new CampRepository(CampsDbFactory);

        _campRoleService = Substitute.For<ICampRoleAssignment>();

        // City Planning is its own assembly: its tests own "the rows actually go"; what
        // Camps must prove is that DeleteCampAsync asks for the deletion, with the right
        // season ids.
        _deletionListener = Substitute.For<ICampDeletionListener>();

        _settingsService = Substitute.For<ISettingsService>();
        _settingsService.GetActiveEventSettings()
            .Returns(Event2026);
        _settingsService.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns([Event2025, Event2026, Event2027]);

        _service = new CampService(
            repo,
            AuditLog,
            Substitute.For<ISystemTeamSync>(),
            _fileStorage,
            Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService),
            new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService,
            _tickets,
            _settingsService,
            CampCaller, Clock,
            NullLogger<CampService>.Instance);
    }

    [HumansTheory]
    [InlineData("OptIn", nameof(CampsAuditActions.CampSeasonCreated))]
    [InlineData("UpdateSeason", nameof(CampsAuditActions.CampUpdated))]
    [InlineData("Withdraw", nameof(CampsAuditActions.CampSeasonWithdrawn))]
    [InlineData("SetStatus", nameof(CampsAuditActions.CampSeasonStatusChanged))]
    [InlineData("Reactivate", nameof(CampsAuditActions.CampSeasonStatusChanged))]
    [InlineData("UpdateCamp", nameof(CampsAuditActions.CampUpdated))]
    [InlineData("DeleteCamp", nameof(CampsAuditActions.CampDeleted))]
    [InlineData("UploadImage", nameof(CampsAuditActions.CampImageUploaded))]
    [InlineData("DeleteImage", nameof(CampsAuditActions.CampImageDeleted))]
    [InlineData("ChangeName", nameof(CampsAuditActions.CampNameChanged))]
    public async Task HumanMutation_AuditsTheActorInsteadOfAJob(string action, string expectedAction)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync();
        var imageId = Guid.Empty;
        switch (action)
        {
            case "OptIn":
                CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2027.Id, RegistrationOpen = true });
                await SaveAllAsync();
                break;
            case "SetStatus":
                season.Status = CampSeasonStatus.Active;
                await SaveAllAsync();
                break;
            case "Reactivate":
                season.Status = CampSeasonStatus.Withdrawn;
                await SaveAllAsync();
                break;
            case "DeleteImage":
                await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "camp.jpg", "image/jpeg", 1);
                imageId = (await CampsDb.CampImages.SingleAsync()).Id;
                break;
        }
        AuditLog.ClearReceivedCalls();

        switch (action)
        {
            case "OptIn": await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, Event2027.Id); break;
            case "UpdateSeason": await _service.As(Caller, TestActorId).UpdateSeasonAsync(camp.Id, season.Id, MakeSeasonData()); break;
            case "Withdraw": await _service.As(Caller, TestActorId).WithdrawSeasonAsync(camp.Id, season.Id); break;
            case "SetStatus": await _service.As(Caller, TestActorId).MarkSeasonFullAsync(camp.Id, season.Id); break;
            case "Reactivate": await _service.As(Caller, TestActorId).ReactivateSeasonAsync(season.Id); break;
            case "UpdateCamp":
                await _service.As(Caller, TestActorId).UpdateCampAsync(new CampUpdateInput(camp.Id, "edited@camp.com", "+34600000000",
                    null, null, false, 1, false, season.Id, "Changed Name", MakeSeasonData()));
                break;
            case "DeleteCamp": await _service.As(Caller, TestActorId).DeleteCampAsync(camp.Id); break;
            case "UploadImage": await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "camp.jpg", "image/jpeg", 1); break;
            case "DeleteImage": await _service.As(Caller, TestActorId).DeleteImageAsync(camp.Id, imageId); break;
            case "ChangeName": await _service.ChangeSeasonNameAsync(camp.Id, season.Id, "Changed Name", actorUserId: TestActorId); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }

        var entries = AuditLog.ReceivedCalls().Select(c => c.GetArguments()).ToList();
        entries.Should().Contain(e => Equals(((AuditActionDefinition)e[0]!).Name, expectedAction));
        entries.Should().OnlyContain(e => e[4] is Guid && Equals(e[4], TestActorId));
    }

    [HumansFact]
    public async Task AutomatedSeasonOptIn_KeepsJobAttribution()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2027.Id, RegistrationOpen = true });
        await SaveAllAsync();
        AuditLog.ClearReceivedCalls();

        await ((ICampSeeding)_service).OptInToSeasonAsync(camp.Id, Event2027.Id);

        var entry = AuditLog.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        entry[0].Should().Be(CampsAuditActions.CampSeasonCreated);
        entry[4].Should().Be(nameof(CampService));
    }

    [HumansFact]
    public async Task CachedCamp_PriorSeasonLead_CanManagePendingRenewal()
    {
        await SeedSettingsAsync();
        await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var leadId = Guid.NewGuid();
        var created = (await _service.As(Caller, leadId).CreateCampAsync("Returning Camp", "camp@example.com",
            "+34600000000", null, null, false, 1, MakeSeasonData(), null, Event2025.Id)).Value!;
        await _service.As(Caller, TestActorId).OptInToSeasonAsync(created.Id, Event2026.Id);

        var services = new ServiceCollection();
        services.AddKeyedScoped<ICampManagement>(CachingCampService.InnerServiceKey, (_, _) => _service);
        services.AddScoped(_ => _settingsService);
        await using var provider = services.BuildServiceProvider();
        var cached = new CachingCampService(provider.GetRequiredService<IServiceScopeFactory>(),
            Clock, NullLogger<CachingCampService>.Instance);

        // Warmup discovers the camp through 2026. Its lead belongs only to the 2025 season.
        var directory = await cached.GetCampsForYearAsync(2026);
        directory.Single().Seasons.Should().ContainSingle(s => s.Year == 2026);
        var camp = await cached.GetCampBySlugAsync(created.Slug);
        camp.Should().NotBeNull();
        camp.Seasons.Should().Contain(s => s.Year == 2025);
        camp.Seasons.Single(s => s.Year == 2026).LeadUserIds.Should().BeEmpty();
        (await cached.GetCampByIdAsync(created.Id)).Should().BeSameAs(camp);

        _userService.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        var handler = new CampAuthorizationHandler(cached, _userService);
        foreach (var (viewerId, allowed) in new[] { (leadId, true), (Guid.NewGuid(), false) })
        {
            var viewer = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, viewerId.ToString())], "test"));
            var context = new AuthorizationHandlerContext([CampOperationRequirement.Manage], viewer, camp);
            await handler.HandleAsync(context);
            context.HasSucceeded.Should().Be(allowed);
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipFoldOrErasure_LeavesOnePendingRequest(bool merge)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SeedUserAsync(source, "Source");
        await SeedUserAsync(target, "Target");
        await _service.As(Caller, source).RequestCampMembershipAsync(camp.Id);
        await _service.As(Caller, target).RequestCampMembershipAsync(camp.Id);
        if (merge)
            await _service.ReassignAsync(source, target, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);
        else
            await _service.EraseForUserAsync(source, CancellationToken.None);

        (await CampsDb.CampMembers.AsNoTracking().CountAsync(m => m.Status == CampMemberStatus.Pending))
            .Should().Be(1);
    }

    [HumansFact]
    public async Task CreateCampAsync_NewCamp_CreatesCampWithPendingSeason()
    {
        await SeedSettingsAsync();
        var leadDef = await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var userId = Guid.NewGuid();

        var camp = (await _service.As(Caller, userId).CreateCampAsync("Camp Funhouse", "camp@fun.com", "+34612345678",
            "https://instagram.com/funhouse", null,
            isSwissCamp: false, timesAtNowhere: 0,
            MakeSeasonData(), historicalNames: null, eventSettingsId: Event2026.Id)).Value!;

        camp.Slug.Should().Be("camp-funhouse");
        camp.CreatedByUserId.Should().Be(userId);

        var season = await CampsDb.CampSeasons.AsNoTracking()
            .FirstOrDefaultAsync(s => s.CampId == camp.Id);
        season.Should().NotBeNull();
        season.Status.Should().Be(CampSeasonStatus.Pending);
        season.Year.Should().Be(2026);
        season.Name.Should().Be("Camp Funhouse");

        var member = await CampsDb.CampMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CampSeasonId == season.Id && m.UserId == userId);
        member.Should().NotBeNull();
        member.Status.Should().Be(CampMemberStatus.Active);

        var assignment = await CampsDb.CampRoleAssignments.AsNoTracking()
            .FirstOrDefaultAsync(a => a.CampMemberId == member.Id);
        assignment.Should().NotBeNull();
        assignment.CampRoleDefinitionId.Should().Be(leadDef.Id);
    }

    [HumansFact]
    public async Task CreateCampAsync_NoLeadDefinition_CreatesWithoutAssignment()
    {
        await SeedSettingsAsync();
        var userId = Guid.NewGuid();

        var camp = (await _service.As(Caller, userId).CreateCampAsync("Camp Seedless", "c@s.com", "+34600000001", null, null,
            false, 0, MakeSeasonData(), null, Event2026.Id)).Value!;

        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);
        (await CampsDb.CampMembers.AsNoTracking().AnyAsync(m => m.CampSeasonId == season.Id && m.UserId == userId))
            .Should().BeTrue();
        (await CampsDb.CampRoleAssignments.AsNoTracking().AnyAsync(a => a.CampSeasonId == season.Id))
            .Should().BeFalse();
    }

    [HumansTheory]
    [InlineData("🔥🔥")]
    [InlineData("日本のキャンプ")]
    public async Task CreateCampAsync_NonAsciiNamesGetDistinctUsableSlugs(string name)
    {
        await SeedSettingsAsync();
        var first = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(name, "camp@test.com", "+34600000000",
            null, null, false, 0, MakeSeasonData(), null, Event2026.Id)).Value!;
        var second = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(name, "camp@test.com", "+34600000000",
            null, null, false, 0, MakeSeasonData(), null, Event2026.Id)).Value!;

        foreach (var camp in new[] { first, second })
        {
            SlugHelper.IsValidKebabSlug(camp.Slug, maxLength: 256).Should().BeTrue();
            var read = await _service.GetCampBySlugAsync(camp.Slug);
            read!.Id.Should().Be(camp.Id);
            read.Seasons.Single().Name.Should().Be(name);
        }
        first.Slug.Should().NotBe(second.Slug);
    }

    [HumansFact]
    public async Task CreateCampAsync_LongNameCollision_SlugFitsBound()
    {
        await SeedSettingsAsync();
        var maxLength = CampsDb.Model.FindEntityType(typeof(Camp))!.FindProperty(nameof(Camp.Slug))!.GetMaxLength()!.Value;
        var name = new string('a', maxLength - 3) + "-bc";
        var slugs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 3; i++)
        {
            var camp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(name, "camp@test.com", "+34600000000",
                null, null, false, 0, MakeSeasonData(), null, Event2026.Id)).Value!;

            SlugHelper.IsValidKebabSlug(camp.Slug, maxLength).Should().BeTrue();
            slugs.Add(camp.Slug).Should().BeTrue();
            (await _service.GetCampBySlugAsync(camp.Slug))!.Seasons.Single().Name.Should().Be(name);
        }
    }

    [HumansFact]
    public async Task CreateCampAsync_ReservedSlug_ThrowsInvalidOperation()
    {
        await SeedSettingsAsync();
        var userId = Guid.NewGuid();

        var act = () => _service.As(Caller, userId).CreateCampAsync("Register", "camp@test.com", "+34600000000",
            null, null, false, 0, MakeSeasonData(), null, Event2026.Id);

        (await act()).ErrorKey.Should().Be("Camps_Flash_ReservedName");
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_NonLead_SeasonIsNull()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        var campInfo = (await _service.GetCampsForYearAsync(2026)).Single(c => c.Id == camp.Id);
        campInfo.GetLeadSeasonIdForYear(camp.CreatedByUserId, 2026)
            .Should().Be(season.Id);
        campInfo.GetLeadSeasonIdForYear(Guid.NewGuid(), 2026)
            .Should().BeNull();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_ProjectsSpecialRoleFacts()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();

        var info = (await _service.GetCampsForYearAsync(2026))
            .Single(c => c.Id == camp.Id);

        info.IsLead(camp.CreatedByUserId).Should().BeTrue();
        info.Active!.LeadUserIds.Should().Contain(camp.CreatedByUserId);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReactivateSeasonAsync_RefusesMissingOrPendingSeasonsWithoutAudit(bool missing)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync(s => s.CampId == camp.Id);
        var updatedAt = season.UpdatedAt;
        var auditCalls = AuditLog.ReceivedCalls().Count();

        var result = await _service.As(Caller, TestActorId).ReactivateSeasonAsync(missing ? Guid.NewGuid() : season.Id);

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be(missing ? "Season not found." : "Cannot reactivate a season with status Pending.");
        await CampsDb.Entry(season).ReloadAsync();
        season.Status.Should().Be(CampSeasonStatus.Pending);
        season.UpdatedAt.Should().Be(updatedAt);
        AuditLog.ReceivedCalls().Count().Should().Be(auditCalls);
    }

    [HumansFact]
    public async Task DeleteCampAsync_MissingCamp_IsRefused()
    {
        var result = await _service.As(Caller, TestActorId).DeleteCampAsync(Guid.NewGuid());

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Camp not found.");
        AuditLog.ReceivedCalls().Should().BeEmpty();
        await _deletionListener.DidNotReceive().CampSeasonsDeletingAsync(
            Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task SeasonReview_RefusesMissingOrNonPendingSeasonsWithoutAudit(bool approve, bool missing)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync(s => s.CampId == camp.Id);
        season.Reject(TestActorId, "Earlier review", Clock.GetCurrentInstant());
        await SaveAllAsync();
        var updatedAt = season.UpdatedAt;
        var auditCalls = AuditLog.ReceivedCalls().Count();
        var seasonId = missing ? Guid.NewGuid() : season.Id;

        var result = approve
            ? await _service.As(Caller, TestActorId).ApproveSeasonAsync(seasonId, null)
            : await _service.As(Caller, TestActorId).RejectSeasonAsync(seasonId, "New review");

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be(missing ? "Season not found."
            : $"Cannot {(approve ? "approve" : "reject")} a season with status Rejected.");
        await CampsDb.Entry(season).ReloadAsync();
        season.Status.Should().Be(CampSeasonStatus.Rejected);
        season.ReviewNotes.Should().Be("Earlier review");
        season.UpdatedAt.Should().Be(updatedAt);
        AuditLog.ReceivedCalls().Count().Should().Be(auditCalls);
    }

    [HumansTheory]
    [InlineData(true, 2000)]
    [InlineData(false, 2000)]
    [InlineData(true, 2001)]
    [InlineData(false, 2001)]
    public async Task SeasonReview_EnforcesStoredNoteLimitBeforeChangingSeason(bool approve, int length)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync(s => s.CampId == camp.Id);
        var updatedAt = season.UpdatedAt;
        var auditCalls = AuditLog.ReceivedCalls().Count();
        var notes = new string('x', length);

        var result = approve
            ? await _service.As(Caller, TestActorId).ApproveSeasonAsync(season.Id, notes)
            : await _service.As(Caller, TestActorId).RejectSeasonAsync(season.Id, notes);

        await CampsDb.Entry(season).ReloadAsync();
        if (length > 2000)
        {
            result.Succeeded.Should().BeFalse();
            result.ErrorMessage.Should().Be("Review notes must be 2000 characters or fewer.");
            season.Status.Should().Be(CampSeasonStatus.Pending);
            season.ReviewNotes.Should().BeNull();
            season.ReviewedByUserId.Should().BeNull();
            season.ResolvedAt.Should().BeNull();
            season.UpdatedAt.Should().Be(updatedAt);
            AuditLog.ReceivedCalls().Count().Should().Be(auditCalls);
        }
        else
        {
            result.Succeeded.Should().BeTrue();
            season.Status.Should().Be(approve ? CampSeasonStatus.Active : CampSeasonStatus.Rejected);
            season.ReviewNotes.Should().Be(notes);
        }
    }

    [HumansFact]
    public async Task ApproveSeasonAsync_PendingSeason_SetsActive()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        var adminId = Guid.NewGuid();

        (await _service.As(Caller, adminId).ApproveSeasonAsync(season.Id, "Looks good"))
            .Succeeded.Should().BeTrue();

        var updated = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        updated.Status.Should().Be(CampSeasonStatus.Active);
        updated.ReviewedByUserId.Should().Be(adminId);
        updated.ReviewNotes.Should().Be("Looks good");
        updated.ResolvedAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task RejectSeasonAsync_PendingSeason_SetsRejected()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);

        (await _service.As(Caller, Guid.NewGuid()).RejectSeasonAsync(season.Id, "Not a real camp"))
            .Succeeded.Should().BeTrue();

        var updated = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        updated.Status.Should().Be(CampSeasonStatus.Rejected);
        updated.ReviewNotes.Should().Be("Not a real camp");
    }

    [HumansTheory]
    [InlineData(2027, false, "Camps_Flash_SeasonNotOpen")]
    [InlineData(2026, false, "Camps_Flash_SeasonAlreadyExists")]
    [InlineData(2026, true, "Camps_Flash_NoPreviousSeason")]
    public async Task OptInToSeasonAsync_RefusesInvalidRenewalsWithoutWriting(int year, bool missingCamp, string key)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var seasonsBefore = await CampsDb.CampSeasons.CountAsync();
        var auditCallsBefore = AuditLog.ReceivedCalls().Count();

        var act = () => _service.As(Caller, TestActorId).OptInToSeasonAsync(missingCamp ? Guid.NewGuid() : camp.Id, EventId(year));

        (await act()).ErrorKey.Should().Be(key);
        (await CampsDb.CampSeasons.CountAsync()).Should().Be(seasonsBefore);
        AuditLog.ReceivedCalls().Count().Should().Be(auditCallsBefore);
    }

    [HumansFact]
    public async Task OptInToSeasonAsync_ReturningCamp_AutoApproves()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        await _service.As(Caller, Guid.NewGuid()).ApproveSeasonAsync(season.Id, null);

        // Open 2027 season in settings
        CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2027.Id, RegistrationOpen = true });
        await SaveAllAsync();

        var newSeason = (await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, Event2027.Id)).Value!;

        newSeason.Status.Should().Be(CampSeasonStatus.Active);
        newSeason.Year.Should().Be(2027);
        newSeason.BlurbLong.Should().Be("A fun camp for everyone"); // copied
    }

    [HumansFact]
    public async Task OptInToSeasonAsync_PreviouslyRejected_GoesPending()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        await _service.As(Caller, Guid.NewGuid()).RejectSeasonAsync(season.Id, "nope");

        CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2027.Id, RegistrationOpen = true });
        await SaveAllAsync();

        var newSeason = (await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, Event2027.Id)).Value!;

        newSeason.Status.Should().Be(CampSeasonStatus.Pending);
    }

    [HumansFact]
    public async Task OptInToSeasonAsync_PendingOnly_GoesPending()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        // Don't approve or reject — season stays Pending

        CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2027.Id, RegistrationOpen = true });
        await SaveAllAsync();

        var newSeason = (await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, Event2027.Id)).Value!;

        newSeason.Status.Should().Be(CampSeasonStatus.Pending);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_NonLead_FilterReturnsFalse()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var userId = Guid.NewGuid();
        var result = (await _service.GetCampsForYearAsync(2026))
            .Single(c => c.Id == camp.Id)
            .IsLead(userId);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_RegularRole_NotEventManager()
    {
        await SeedSettingsAsync();
        var (campId, seasonId) = await SeedCampWithSeasonAsync();
        var regularDef = await SeedRegularDefinitionAsync();
        var userId = Guid.NewGuid();
        await SeedRoleAssignmentAsync(seasonId, regularDef.Id, userId);

        var result = (await _service.GetCampsForYearAsync(2026))
            .Single(camp => camp.Id == campId)
            .IsEventManager(userId);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_EventManagerRole_IsFilterable()
    {
        await SeedSettingsAsync();
        var (campId, seasonId) = await SeedCampWithSeasonAsync();
        var leadDef = await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var userId = Guid.NewGuid();
        await SeedRoleAssignmentAsync(seasonId, leadDef.Id, userId);

        var result = (await _service.GetCampsForYearAsync(2026))
            .Where(camp => camp.IsEventManager(userId))
            .ToList();

        result.Should().ContainSingle(c => c.Id == campId);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_WorkshopAssignment_IsFilterable()
    {
        await SeedSettingsAsync();
        var (campId, seasonId) = await SeedCampWithSeasonAsync();
        var workshopDef = await SeedSpecialDefinitionAsync(CampSpecialRole.Workshop);
        var userId = Guid.NewGuid();
        await SeedRoleAssignmentAsync(seasonId, workshopDef.Id, userId);

        var result = (await _service.GetCampsForYearAsync(2026))
            .Where(camp => camp.IsEventManager(userId))
            .ToList();

        result.Should().ContainSingle(c => c.Id == campId);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_CreatorLead_IsFilterable()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync(); // creator is seeded as a role-backed Camp Lead.

        var result = (await _service.GetCampsForYearAsync(2026))
            .Where(info => info.IsEventManager(camp.CreatedByUserId))
            .ToList();

        result.Should().ContainSingle(c => c.Id == camp.Id);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_LeadRoleHolders_AreFilterable()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync(); // creator is a role-backed Camp Lead.
        var seasonId = (await CampsDb.CampSeasons
            .Where(s => s.CampId == camp.Id)
            .OrderByDescending(s => s.Year)
            .FirstAsync()).Id;
        var leadDef = await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        await SeedRoleAssignmentAsync(seasonId, leadDef.Id, camp.CreatedByUserId);

        var result = (await _service.GetCampsForYearAsync(2026))
            .Where(info => info.IsEventManager(camp.CreatedByUserId))
            .ToList();

        result.Should().ContainSingle(c => c.Id == camp.Id);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_ManagerWithoutSeason_IsExcluded()
    {
        await SeedSettingsAsync();
        var (_, seasonId) = await SeedCampWithSeasonAsync(); // season is 2026.
        var leadDef = await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var userId = Guid.NewGuid();
        await SeedRoleAssignmentAsync(seasonId, leadDef.Id, userId);

        var result = (await _service.GetCampsForYearAsync(2027))
            .Where(camp => camp.IsEventManager(userId))
            .ToList();

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_NonEventManager_FilterReturnsEmpty()
    {
        await SeedSettingsAsync();
        await SeedCampWithSeasonAsync();

        var userId = Guid.NewGuid();
        var result = (await _service.GetCampsForYearAsync(2026))
            .Where(camp => camp.IsEventManager(userId))
            .ToList();

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_ProjectsPublicApiFacts()
    {
        await SeedSettingsAsync();

        var zebraCamp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(
            "Zebra Camp",
            "zebra@camp.com",
            "+34600000000",
            null,
            [new CampLink { Url = "https://example.com/zebra", Platform = "Website" }],
            isSwissCamp: true,
            timesAtNowhere: 3,
            MakeSeasonData() with
            {
                BlurbShort = "Zebra short",
                BlurbLong = "Zebra long",
                AcceptingMembers = YesNoMaybe.Maybe,
                KidsWelcome = YesNoMaybe.Yes,
                SoundZone = SoundZone.Red,
                Vibes = [CampVibe.LiveMusic]
            },
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        var alphaCamp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(
            "Alpha Camp",
            "alpha@camp.com",
            "+34600000001",
            "https://example.com/alpha",
            null,
            isSwissCamp: false,
            timesAtNowhere: 1,
            MakeSeasonData() with
            {
                BlurbShort = "Alpha short",
                BlurbLong = "Alpha long",
                AcceptingMembers = YesNoMaybe.Yes,
                KidsWelcome = YesNoMaybe.No,
                SoundZone = SoundZone.Green,
                Vibes = [CampVibe.ChillOut]
            },
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        await ApproveLatestSeasonAsync(zebraCamp.Id);
        await ApproveLatestSeasonAsync(alphaCamp.Id);

        CampsDb.CampImages.Add(new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = zebraCamp.Id,
            StoragePath = "uploads/camps/zebra.jpg",
            SortOrder = 1,
            UploadedAt = Clock.GetCurrentInstant()
        });
        await SaveAllAsync();

        var summaries = (await _service.GetCampsForYearAsync(2026))
            .Select(camp => new
            {
                Camp = camp,
                Season = camp.Seasons.Single(season => season.Year == 2026)
            })
            .OrderBy(row => row.Season.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        summaries.Select(row => row.Season.Name).Should().Equal("Alpha Camp", "Zebra Camp");
        summaries[0].Season.BlurbShort.Should().Be("Alpha short");
        summaries[0].Season.BlurbLong.Should().Be("Alpha long");
        summaries[0].Season.Status.Should().Be(CampSeasonStatus.Active);
        summaries[0].Camp.WebOrSocialUrl.Should().Be("https://example.com/alpha");
        summaries[1].Camp.Images.Should().ContainSingle(image => image.Url == "/uploads/camps/zebra.jpg");
        summaries[1].Camp.Links.Should().ContainSingle();
        summaries[1].Season.AcceptingMembers.Should().Be(YesNoMaybe.Maybe);
        summaries[1].Season.KidsWelcome.Should().Be(YesNoMaybe.Yes);
        summaries[1].Season.SoundZone.Should().Be(SoundZone.Red);
        summaries[1].Season.Vibes.Should().Equal(CampVibe.LiveMusic);
        summaries[1].Camp.IsSwissCamp.Should().BeTrue();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_ProjectsPlacementFacts()
    {
        await SeedSettingsAsync();

        var bravoCamp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(
            "Bravo Camp",
            "bravo@camp.com",
            "+34600000002",
            null,
            null,
            isSwissCamp: false,
            timesAtNowhere: 0,
            MakeSeasonData() with
            {
                MemberCount = 42,
                SpaceRequirement = SpaceSize.Sqm800,
                SoundZone = SoundZone.Blue,
                ElectricalGrid = ElectricalGrid.Red
            },
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        var alphaCamp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(
            "Alpha Camp",
            "alpha2@camp.com",
            "+34600000003",
            null,
            null,
            isSwissCamp: false,
            timesAtNowhere: 0,
            MakeSeasonData() with
            {
                MemberCount = 10,
                SpaceRequirement = SpaceSize.Sqm300,
                SoundZone = SoundZone.Green,
                ElectricalGrid = ElectricalGrid.Yellow
            },
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        await ApproveLatestSeasonAsync(bravoCamp.Id);
        await ApproveLatestSeasonAsync(alphaCamp.Id);

        var placements = (await _service.GetCampsForYearAsync(2026))
            .Select(camp => new
            {
                Camp = camp,
                Season = camp.Seasons.Single(season => season.Year == 2026)
            })
            .OrderBy(row => row.Season.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        placements.Select(row => row.Season.Name).Should().Equal("Alpha Camp", "Bravo Camp");
        placements[1].Season.MemberCount.Should().Be(42);
        placements[1].Season.SpaceRequirement.Should().Be(SpaceSize.Sqm800);
        placements[1].Season.SoundZone.Should().Be(SoundZone.Blue);
        placements[1].Season.ElectricalGrid.Should().Be(ElectricalGrid.Red);
        placements[1].Season.Status.Should().Be(CampSeasonStatus.Active);
    }

    [HumansFact]
    public async Task GetCampBySlugAsync_ProjectsDetailPageFacts()
    {
        await SeedSettingsAsync();
        var leadUserId = Guid.NewGuid();
        await SeedUserAsync(leadUserId, "Camp Lead");

        var camp = (await _service.As(Caller, leadUserId).CreateCampAsync(
            "Fallback Camp",
            "fallback@camp.com",
            "+34600000004",
            "https://example.com/fallback",
            null,
            isSwissCamp: true,
            timesAtNowhere: 4,
            MakeSeasonData(),
            historicalNames: ["Old Fallback"],
            eventSettingsId: Event2026.Id)).Value!;

        await ApproveLatestSeasonAsync(camp.Id);

        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        season.NameLockDate = new LocalDate(2026, 3, 1);
        foreach (var status in new[] { CampMemberStatus.Active, CampMemberStatus.Pending, CampMemberStatus.Removed })
            CampsDb.CampMembers.Add(new CampMember
            {
                Id = Guid.NewGuid(),
                CampSeasonId = season.Id,
                UserId = Guid.NewGuid(),
                Status = status,
                HasEarlyEntry = true,
                RequestedAt = Clock.GetCurrentInstant(),
            });

        CampsDb.CampImages.Add(new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            StoragePath = "uploads/camps/fallback.jpg",
            SortOrder = 1,
            UploadedAt = Clock.GetCurrentInstant()
        });

        await SaveAllAsync();

        var detail = await _service.GetCampBySlugAsync(camp.Slug);

        detail.Should().NotBeNull();
        detail.Slug.Should().Be(camp.Slug);
        detail.WebOrSocialUrl.Should().Be("https://example.com/fallback");
        detail.HistoricalNames.Should().Contain("Old Fallback");
        detail.Images.Should().ContainSingle(image => image.Url == "/uploads/camps/fallback.jpg");
        detail.HideHistoricalNames.Should().BeFalse();

        var seasonInfo = detail.GetSeasonForEvent(Event2027.Id, fallbackToLatestSeason: true);
        seasonInfo.Should().NotBeNull();
        seasonInfo.Year.Should().Be(2026);
        seasonInfo.IsNameLocked(new LocalDate(2026, 3, 2)).Should().BeTrue();
        seasonInfo.KidsVisiting.Should().Be(KidsVisitingPolicy.DaytimeOnly);
        seasonInfo.HasPerformanceSpace.Should().Be(PerformanceSpaceStatus.Yes);
        seasonInfo.JoinedMemberCount.Should().Be(2);
        seasonInfo.EeGrantedCount.Should().Be(1);
        seasonInfo.Members.Should().HaveCount(3);
        var byId = (await _service.GetCampByIdAsync(camp.Id))!.Seasons.Single();
        var byYear = (await _service.GetCampsForYearAsync(2026))
            .Single(row => row.Id == camp.Id).Seasons.Single();
        byId.JoinedMemberCount.Should().Be(seasonInfo.JoinedMemberCount);
        byYear.EeGrantedCount.Should().Be(seasonInfo.EeGrantedCount);
        var directSeason = await _service.GetCampSeasonByIdAsync(season.Id);
        directSeason!.JoinedMemberCount.Should().BeNull("the direct season repository read does not load members");
        directSeason.EeGrantedCount.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(CampSeasonStatus.Pending, false)]
    [InlineData(CampSeasonStatus.Active, true)]
    [InlineData(CampSeasonStatus.Full, true)]
    [InlineData(CampSeasonStatus.Rejected, false)]
    [InlineData(CampSeasonStatus.Withdrawn, false)]
    public void IsPublic_OnlyActiveOrFull_IsTrue(CampSeasonStatus status, bool expected)
    {
        var season = new CampSeasonInfo(
            Guid.NewGuid(), Guid.NewGuid(), 2026, null, "Camp", string.Empty, string.Empty,
            [], status, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null);

        season.IsPublic.Should().Be(expected);
    }

    [HumansFact]
    public async Task GetSeasonForEventWithoutFallback_SeasonMissing_ReturnsNull()
    {
        await SeedSettingsAsync();
        var leadUserId = Guid.NewGuid();
        await SeedUserAsync(leadUserId, "No Fallback Lead");

        var camp = (await _service.As(Caller, leadUserId).CreateCampAsync(
            "No Fallback Camp",
            "nofollow@camp.com",
            "+34600000005",
            null,
            null,
            isSwissCamp: false,
            timesAtNowhere: 0,
            MakeSeasonData(),
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        await ApproveLatestSeasonAsync(camp.Id);

        var detail = await _service.GetCampBySlugAsync(camp.Slug);

        detail.Should().NotBeNull();
        detail.GetSeasonForEvent(Event2027.Id).Should().BeNull();
    }

    [HumansFact]
    public async Task GetSettingsAsync_PublicYear_ResolvesFromActiveEventSettings()
    {
        await SeedSettingsAsync();
        _settingsService.GetActiveEventSettings()
            .Returns(BurnFixtures.Burn(year: 2031));

        var settings = await _service.GetSettingsAsync();

        settings.PublicYear.Should().Be(2031);
    }

    [HumansFact]
    public async Task GetSettingsAsync_NoActiveEvent_UsesClockYear()
    {
        await SeedSettingsAsync();
        _settingsService.GetActiveEventSettings()
            .Returns((EventSettingsInfo?)null);

        var settings = await _service.GetSettingsAsync();

        settings.PublicYear.Should().Be(Clock.GetCurrentInstant().InUtc().Year);
    }

    [HumansTheory]
    [InlineData("Open")]
    [InlineData("Close")]
    [InlineData("LockDate")]
    public async Task SeasonSettingsWrites_AuditCommittedState(string action)
    {
        await SeedSettingsAsync();
        await CreateTestCampAsync();
        var actorId = Guid.NewGuid();
        var lockDate = new LocalDate(2026, 3, 1);
        var (e2026, e2027) = StubTwoEvents();
        AuditLog.ClearReceivedCalls();
        var observedSave = false;
        AuditLog.When(a => a.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()))
            .Do(_ => observedSave = action switch
            {
                "Open" => CampsDb.CampEventSettings.AsNoTracking().Single(r => r.EventSettingsId == e2027.Id).RegistrationOpen,
                "Close" => !CampsDb.CampEventSettings.AsNoTracking().Single(r => r.EventSettingsId == e2026.Id).RegistrationOpen,
                "LockDate" => CampsDb.CampSeasons.AsNoTracking().Single().NameLockDate == lockDate,
                _ => false
            });

        switch (action)
        {
            case "Open": await _service.As(Caller, actorId).OpenSeasonAsync(e2027.Id); break;
            case "Close": await _service.As(Caller, actorId).CloseSeasonAsync(e2026.Id); break;
            case "LockDate": await _service.As(Caller, actorId).SetNameLockDateAsync(Event2026.Id, lockDate); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }

        var expectedAction = action switch
        {
            "Open" => CampsAuditActions.CampRegistrationOpened,
            "Close" => CampsAuditActions.CampRegistrationClosed,
            "LockDate" => CampsAuditActions.CampNameLockDateChanged,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var arguments = AuditLog.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        arguments[0].Should().Be(expectedAction);
        var (entityType, entityId, mentions) = action switch
        {
            "Open" => (nameof(CampEventSettings), e2027.Id, e2027.EventName),
            "Close" => (nameof(CampEventSettings), e2026.Id, e2026.EventName),
            _ => (nameof(CampSettings), (await CampsDb.CampSettings.AsNoTracking().SingleAsync()).Id, "2026")
        };
        arguments[1].Should().Be(entityType);
        arguments[2].Should().Be(entityId);
        arguments[3]!.ToString().Should().Contain(mentions);
        arguments[4].Should().Be(actorId);
        observedSave.Should().BeTrue();
    }

    [HumansFact]
    public async Task SeasonSettingsWrites_UnchangedValues_LeaveNoAudit()
    {
        await SeedSettingsAsync();
        await CreateTestCampAsync();
        var actorId = Guid.NewGuid();
        var lockDate = new LocalDate(2026, 3, 1);
        await _service.As(Caller, actorId).SetNameLockDateAsync(Event2026.Id, lockDate);
        var (e2026, e2027) = StubTwoEvents();
        AuditLog.ClearReceivedCalls();

        // Persisting the existing open/closed states is not a logical registration change.
        await _service.As(Caller, actorId).OpenSeasonAsync(e2026.Id);
        await _service.As(Caller, actorId).CloseSeasonAsync(e2027.Id);
        await _service.As(Caller, actorId).SetNameLockDateAsync(Event2026.Id, lockDate);
        await _service.As(Caller, actorId).SetNameLockDateAsync(Event2027.Id, lockDate);

        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Registration_NewEvent_StartsClosed()
    {
        await SeedSettingsAsync();
        var (e2026, e2027) = StubTwoEvents();
        CampsDb.CampEventSettings.RemoveRange(CampsDb.CampEventSettings);
        await SaveAllAsync();

        (await _service.GetSettingsAsync()).OpenSeasons.Should().BeEmpty();

        await _service.As(Caller, Guid.NewGuid()).OpenSeasonAsync(e2027.Id);
        await _service.As(Caller, Guid.NewGuid()).CloseSeasonAsync(e2026.Id);

        (await _service.GetSettingsAsync()).OpenSeasons.Should().Equal(2027);
        (await _service.GetRegistrationByEventAsync()).Should().BeEquivalentTo(new[]
        {
            new CampEventRegistration(e2027.Id, e2027.EventName, 2027, true) { GateOpeningDate = e2027.GateOpeningDate },
            new CampEventRegistration(e2026.Id, e2026.EventName, 2026, false) { GateOpeningDate = e2026.GateOpeningDate }
        });
    }

    [HumansFact]
    public async Task SetRegistrationInfoAsync_Blank_StoresEmptyNotNull()
    {
        await SeedSettingsAsync();
        var (_, e2027) = StubTwoEvents();
        var actorId = Guid.NewGuid();

        await _service.As(Caller, actorId).SetRegistrationInfoAsync(e2027.Id, "  Bring water.  ");
        await _service.As(Caller, actorId).SetRegistrationInfoAsync(e2027.Id, "Bring water.");

        (await _service.GetRegistrationByEventAsync()).Single(r => r.EventSettingsId == e2027.Id)
            .RegistrationInfo.Should().Be("Bring water.");
        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampRegistrationInfoUpdated, nameof(CampEventSettings), e2027.Id,
            Arg.Is<string>(d => d.Contains(e2027.EventName)), actorId, Arg.Any<Guid?>(), Arg.Any<string?>());

        await _service.As(Caller, actorId).SetRegistrationInfoAsync(e2027.Id, "   ");

        (await _service.GetRegistrationByEventAsync()).Single(r => r.EventSettingsId == e2027.Id)
            .RegistrationInfo.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Registration_LaterEventInOpenYear_StartsClosed()
    {
        await SeedSettingsAsync();
        var (e2026, e2027) = StubTwoEvents();
        var second2026 = BurnFixtures.Burn(id: Guid.NewGuid(), eventName: "Autumn 2026", year: 2026,
            gateOpeningDate: new LocalDate(2026, 10, 1));
        _settingsService.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([e2026, e2027, second2026]);

        var registration = await _service.GetRegistrationByEventAsync();

        registration.Single(r => r.EventSettingsId == e2026.Id).RegistrationOpen.Should().BeTrue();
        registration.Single(r => r.EventSettingsId == second2026.Id).RegistrationOpen.Should().BeFalse();
    }

    [HumansFact]
    public async Task CreateCampAsync_StampsTheSeasonWithTheChosenEvent()
    {
        await SeedSettingsAsync();

        await CreateTestCampAsync();

        (await CampsDb.CampSeasons.AsNoTracking().SingleAsync()).EventSettingsId.Should().Be(Event2026.Id);
    }

    [HumansFact]
    public async Task OptInToSeasonAsync_SecondEvent_GetsOwnSeason()
    {
        await SeedSettingsAsync();
        var autumn = await StubAutumn2026Async();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);

        var result = await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, autumn.Id);

        result.ErrorKey.Should().BeNull();
        result.Value!.Year.Should().Be(2026);
        result.Value.EventSettingsId.Should().Be(autumn.Id);
        (await _service.GetCampsForEventAsync(autumn.Id)).Single().Seasons.Should()
            .ContainSingle().Which.Id.Should().Be(result.Value.Id);
        (await _service.GetCampsForEventAsync(Event2026.Id)).Single().Seasons.Should()
            .ContainSingle().Which.Id.Should().NotBe(result.Value.Id);
        (await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, autumn.Id)).ErrorKey
            .Should().Be("Camps_Flash_SeasonAlreadyExists");
    }

    [HumansFact]
    public async Task GetCampsForEventAsync_UnassignedSeason_IsExcluded()
    {
        await SeedSettingsAsync();
        var autumn = await StubAutumn2026Async();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync();
        season.EventSettingsId = null;
        season.Status = CampSeasonStatus.Active;
        await SaveAllAsync();

        (await _service.GetCampsForEventAsync(Event2026.Id, CancellationToken.None)).Should().BeEmpty();
        (await _service.GetCampsForEventAsync(autumn.Id, CancellationToken.None)).Should().BeEmpty();
        (await _service.GetCampSeasonByIdAsync(season.Id, CancellationToken.None))!.EventSettingsId.Should().BeNull();
        (await _service.As(Caller, Guid.NewGuid()).RequestCampMembershipAsync(camp.Id, CancellationToken.None)).MessageKey
            .Should().Be("Camps_Flash_RequestNoOpenSeason");
        (await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, Event2026.Id, CancellationToken.None)).Value!
            .EventSettingsId.Should().Be(Event2026.Id);
    }

    [HumansFact]
    public async Task RequestCampMembershipAsync_TwoSeasons_JoinsActiveEvent()
    {
        await SeedSettingsAsync();
        var autumn = await StubAutumn2026Async();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        await _service.As(Caller, TestActorId).OptInToSeasonAsync(camp.Id, autumn.Id);
        var summerSeasonId = (await CampsDb.CampSeasons.SingleAsync(s => s.EventSettingsId == Event2026.Id)).Id;
        var userId = Guid.NewGuid();

        await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id, CancellationToken.None);
        (await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == userId, CancellationToken.None)).CampSeasonId
            .Should().Be(summerSeasonId);
    }

    /// <summary>A second 2026 event, later than <see cref="Event2026"/> and open for camp registration.</summary>
    private async Task<EventSettingsInfo> StubAutumn2026Async()
    {
        var autumn = BurnFixtures.Burn(eventName: "Autumn 2026", year: 2026, gateOpeningDate: new LocalDate(2026, 10, 1));
        _settingsService.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns([Event2025, Event2026, autumn, Event2027]);
        CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = autumn.Id, RegistrationOpen = true });
        await SaveAllAsync();
        return autumn;
    }

    private static Guid EventId(int year) => new[] { Event2025, Event2026, Event2027 }.Single(e => e.Year == year).Id;

    private (EventSettingsInfo E2026, EventSettingsInfo E2027) StubTwoEvents()
    {
        _settingsService.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Event2026, Event2027]);
        return (Event2026, Event2027);
    }

    [HumansFact]
    public async Task GetSettingsAsync_IncludesOpenSeasonNameLockDates()
    {
        await SeedSettingsAsync();
        await CreateTestCampAsync();
        var lockDate = new LocalDate(2026, 3, 1);

        await _service.As(Caller, Guid.NewGuid()).SetNameLockDateAsync(Event2026.Id, lockDate);

        var settings = await _service.GetSettingsAsync();

        settings.NameLockDates.Should().ContainKey(Event2026.Id);
        settings.NameLockDates[Event2026.Id].Should().Be(lockDate);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_AfterUploadImageAsync_RefreshesImageFacts()
    {
        await SeedSettingsAsync();

        var camp = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync(
            "Cache Image Camp",
            "cache-image@camp.com",
            "+34600000006",
            null,
            null,
            isSwissCamp: false,
            timesAtNowhere: 0,
            MakeSeasonData(),
            historicalNames: null,
            eventSettingsId: Event2026.Id)).Value!;

        await ApproveLatestSeasonAsync(camp.Id);

        var beforeUpload = await _service.GetCampsForYearAsync(2026);

        beforeUpload.Single(info => info.Id == camp.Id).Images.Should().BeEmpty();

        await using var imageStream = new MemoryStream([1, 2, 3, 4]);
        var uploadResult = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, imageStream, "camp.jpg", "image/jpeg", imageStream.Length);

        uploadResult.Succeeded.Should().BeTrue();

        var afterUpload = await _service.GetCampsForYearAsync(2026);

        afterUpload.Single(info => info.Id == camp.Id).Images.Should().NotBeEmpty();
    }

    [HumansFact(Timeout = 10000)]
    public async Task ChangeSeasonNameAsync_LogsOldNameToHistory()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        await _service.As(Caller, Guid.NewGuid()).ApproveSeasonAsync(season.Id, null);

        await _service.ChangeSeasonNameAsync(camp.Id, season.Id, "New Name", actorUserId: TestActorId);

        var updated = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        updated.Name.Should().Be("New Name");

        var historical = await CampsDb.CampHistoricalNames
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.CampId == camp.Id && h.Source == CampNameSource.NameChange);
        historical.Should().NotBeNull();
        historical.Name.Should().Be("Test Camp");
    }

    [HumansFact]
    public async Task ChangeSeasonNameAsync_AfterLockDate_Throws()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);
        await _service.As(Caller, Guid.NewGuid()).ApproveSeasonAsync(season.Id, null);

        // Set lock date in the past
        season.NameLockDate = new LocalDate(2026, 3, 1);
        await SaveAllAsync();

        var act = () => _service.ChangeSeasonNameAsync(camp.Id, season.Id, "Too Late", actorUserId: TestActorId);
        (await act()).ErrorKey.Should().Be("Camps_Edit_NameLocked");
    }

    [HumansFact]
    public async Task RequestCampMembershipAsync_OpenSeason_CreatesPending()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");

        var result = await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id, TestContext.Current.CancellationToken);
        result.MessageKey.Should().Be("Camps_Flash_RequestCreated");
        result.NoticeLevel.Should().Be(CampMemberRequestNoticeLevel.Success);
        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.UserId == userId, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Pending);
        member.UserId.Should().Be(userId);
    }

    [HumansFact]
    public async Task RequestCampMembershipAsync_NoOpenSeason_ReturnsNoOpenSeason()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");

        var result = await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id, TestContext.Current.CancellationToken);
        result.MessageKey.Should().Be("Camps_Flash_RequestNoOpenSeason");
        result.NoticeLevel.Should().Be(CampMemberRequestNoticeLevel.Error);
        // The creator is an Active member; assert no row was created for the requester.
        (await CampsDb.CampMembers.AsNoTracking().AnyAsync(m => m.UserId == userId)).Should().BeFalse();
    }

    [HumansFact]
    public async Task RequestCampMembershipAsync_FullSeason_StillAcceptsRequest()
    {
        // Full is informational only: it does not gate join requests, since Humans doesn't
        // yet know everyone actually in the camp.
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);
        await _service.As(Caller, TestActorId).MarkSeasonFullAsync(camp.Id, season.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");

        var result = await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id, TestContext.Current.CancellationToken);
        result.MessageKey.Should().Be("Camps_Flash_RequestCreated");
        result.NoticeLevel.Should().Be(CampMemberRequestNoticeLevel.Success);
        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.UserId == userId, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Pending);
        member.UserId.Should().Be(userId);
    }

    [HumansFact]
    public async Task RequestCampMembershipAsync_AlreadyPending_IsIdempotent()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");

        var first = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        var second = await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id, TestContext.Current.CancellationToken);

        second.MessageKey.Should().Be("Camps_Flash_RequestAlreadyPending");
        second.NoticeLevel.Should().Be(CampMemberRequestNoticeLevel.Info);
        var stored = (await CampsDb.CampMembers.AsNoTracking().Where(m => m.UserId == userId)
            .ToListAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        stored.Id.Should().Be(first.Id);
    }

    public static TheoryData<string, NotificationSourceDefinition> MembershipChangeNotices => new()
    {
        { "ApproveMember", CampsNotificationSources.CampMembershipApproved },
        { "RejectMember", CampsNotificationSources.CampMembershipRejected },
        { "RejectSeason", CampsNotificationSources.CampMembershipSeasonClosed },
        { "WithdrawSeason", CampsNotificationSources.CampMembershipSeasonClosed },
    };

    [HumansTheory]
    [MemberData(nameof(MembershipChangeNotices))]
    public async Task CommittedMembershipChange_FinishesNoticeAfterRequestCancellation(string action, NotificationSourceDefinition source)
    {
        using var requestCancellation = new CancellationTokenSource();
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Requester");
        var request = await RequestMemberAsync(camp.Id, userId, CancellationToken.None);
        ClearAllTrackers();
        var season = await CampsDb.CampSeasons.SingleAsync(row => row.CampId == camp.Id);
        if (string.Equals(action, "RejectSeason", StringComparison.Ordinal))
        {
            season.Status = CampSeasonStatus.Pending;
            await SaveAllAsync();
        }
        var actorId = Guid.NewGuid();
        AuditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            actorId, Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(async _ => await requestCancellation.CancelAsync());
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return ValueTask.FromResult<UserInfo?>(null);
        });
        Notifier.ClearReceivedCalls();

        var succeeded = action switch
        {
            "ApproveMember" => (await _service.As(Caller, actorId).ApproveCampMemberAsync(camp.Id, request.Id, requestCancellation.Token)).Succeeded,
            "RejectMember" => (await _service.As(Caller, actorId).RejectCampMemberAsync(camp.Id, request.Id, requestCancellation.Token)).Succeeded,
            "RejectSeason" => (await _service.As(Caller, actorId).RejectSeasonAsync(season.Id, "Closed", requestCancellation.Token)).Succeeded,
            _ => (await _service.As(Caller, actorId).WithdrawSeasonAsync(camp.Id, season.Id, requestCancellation.Token)).Succeeded,
        };

        succeeded.Should().BeTrue();
        requestCancellation.IsCancellationRequested.Should().BeTrue();
        var notice = Notifier.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        notice[0].Should().Be(source);
        ((IReadOnlyList<Guid>)notice[4]!).Should().ContainSingle().Which.Should().Be(userId);
        notice[10].Should().Be(CancellationToken.None);
        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync(row => row.Id == request.Id, CancellationToken.None);
        member.Status.Should().Be(action switch
        {
            "ApproveMember" => CampMemberStatus.Active,
            "RejectMember" => CampMemberStatus.Removed,
            _ => CampMemberStatus.Pending,
        });
        var storedSeason = await CampsDb.CampSeasons.AsNoTracking().SingleAsync(row => row.Id == season.Id);
        storedSeason.Status.Should().Be(action switch
        {
            "RejectSeason" => CampSeasonStatus.Rejected,
            "WithdrawSeason" => CampSeasonStatus.Withdrawn,
            _ => CampSeasonStatus.Active,
        });
    }

    [HumansTheory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("close")]
    public async Task MembershipNotices_LongNamesDispatchFullCopy(string action)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.SingleAsync(row => row.CampId == camp.Id);
        var name = new string('x', 168) + "😀" + new string('x', 86);
        season.Name = name;
        await CampsDb.SaveChangesAsync();
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Requester");
        var request = await RequestMemberAsync(camp.Id, userId, CancellationToken.None);
        switch (action)
        {
            case "approve": await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, CancellationToken.None); break;
            case "reject": await _service.As(Caller, Guid.NewGuid()).RejectCampMemberAsync(camp.Id, request.Id, CancellationToken.None); break;
            default: await _service.As(Caller, TestActorId).WithdrawSeasonAsync(camp.Id, season.Id, CancellationToken.None); break;
        }
        var args = Notifier.ReceivedCalls().Single().GetArguments();
        args[3].Should().Be(action switch
        {
            "approve" => $"Your request to join {name} was approved",
            "reject" => $"Your request to join {name} was not approved",
            _ => $"The {season.Year} season for {name} is no longer open"
        });
        args[5].Should().Be(string.Equals(action, "close", StringComparison.Ordinal)
            ? "Your pending request to join this camp won't be reviewed because the season was withdrawn or rejected."
            : null);
    }

    [HumansTheory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("lookup-failure")]
    public async Task MembershipNotices_UseRecipientLanguageWithLookupFailureFallback(string action)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, CancellationToken.None);
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = userId, PreferredLanguage = "es" }, [], [], null)));
        if (string.Equals(action, "lookup-failure", StringComparison.Ordinal))
            _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<UserInfo?>(new IOException("Language lookup unavailable")));

        var rejected = string.Equals(action, "reject", StringComparison.Ordinal);
        if (rejected)
            await _service.As(Caller, Guid.NewGuid()).RejectCampMemberAsync(camp.Id, request.Id, CancellationToken.None);
        else
            await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, CancellationToken.None);

        var source = rejected ? CampsNotificationSources.CampMembershipRejected : CampsNotificationSources.CampMembershipApproved;
        var args = Notifier.ReceivedCalls().Where(call => call.GetArguments()[0] is NotificationSourceDefinition value && value == source)
            .Single().GetArguments();
        ((IReadOnlyList<Guid>)args[4]!).Should().ContainSingle().Which.Should().Be(userId);
        var name = camp.Seasons.Single().Name;
        args[3].Should().Be(action switch
        {
            "approve" => $"Se aprobó tu solicitud para unirte a {name}",
            "reject" => $"No se aprobó tu solicitud para unirte a {name}",
            _ => $"Your request to join {name} was approved"
        });
        if (!rejected)
        {
            args[6].Should().Be($"/Barrios/{camp.Slug}/Season/{camp.Seasons.Single().EventSettingsId}");
            args[7].Should().Be(string.Equals(action, "lookup-failure", StringComparison.Ordinal) ? "View camp" : "Ver campamento");
        }
    }

    [HumansTheory]
    [InlineData("Approve", "Camps_Flash_ApproveRequiresPending")]
    [InlineData("Reject", "Camps_Flash_RejectRequiresPending")]
    [InlineData("Remove", "Camps_Flash_RemoveRequiresActive")]
    public async Task ManagedMembershipAction_WrongStatus_ReturnsLocalizedGuardKey(string action, string key)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, CancellationToken.None);
        var actorId = Guid.NewGuid();
        if (action is "Approve" or "Reject") await _service.As(Caller, actorId).ApproveCampMemberAsync(camp.Id, request.Id, CancellationToken.None);
        var previousStatus = action is "Remove" ? CampMemberStatus.Pending : CampMemberStatus.Active;
        Func<Task<CampMembershipMutationResult>> act = action switch
        {
            "Approve" => () => _service.As(Caller, actorId).ApproveCampMemberAsync(camp.Id, request.Id, CancellationToken.None),
            "Reject" => () => _service.As(Caller, actorId).RejectCampMemberAsync(camp.Id, request.Id, CancellationToken.None),
            "Remove" => () => _service.As(Caller, actorId).RemoveCampMemberAsync(camp.Id, request.Id, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        (await act()).ErrorMessage.Should().Be(key);
        (await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.Id == request.Id, CancellationToken.None)).Status.Should().Be(previousStatus);
    }

    [HumansFact]
    public async Task ApproveCampMemberAsync_InactiveEvent_LinksToSeason()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        var approverId = Guid.NewGuid();
        _settingsService.GetActiveEventSettings().Returns(Event2027);

        await _service.As(Caller, approverId).ApproveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Active);
        member.ConfirmedByUserId.Should().Be(approverId);
        member.ConfirmedAt.Should().NotBeNull();

        await Notifier.Received(1).SendAsync(
            CampsNotificationSources.CampMembershipApproved,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == userId),
            Arg.Any<string?>(),
            $"/Barrios/{camp.Slug}/Season/{camp.Seasons.Single().EventSettingsId}",
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApproveCampMemberAsync_CrossCampMemberId_Throws()
    {
        // The controller authorizes camp A, but the attacker submits camp B's member id.
        await SeedSettingsAsync();
        var campA = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(campA.Id);
        var campB = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Other Camp", "other@camp.com", "+34600000001",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await ApproveLatestSeasonAsync(campB.Id);

        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var requestInCampB = await RequestMemberAsync(campB.Id, userId, TestContext.Current.CancellationToken);

        // A lead of camp A tries to approve a member belonging to camp B.
        var act = () => _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(campA.Id, requestInCampB.Id, TestContext.Current.CancellationToken);
        (await act()).ErrorMessage.Should().Be("Camps_Flash_RoleMemberNotFound");

        // Camp B's pending row is untouched.
        var memberB = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == requestInCampB.Id, TestContext.Current.CancellationToken);
        memberB.Status.Should().Be(CampMemberStatus.Pending);
    }

    [HumansFact]
    public async Task RejectCampMemberAsync_CrossCampMemberId_Throws()
    {
        await SeedSettingsAsync();
        var campA = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(campA.Id);
        var campB = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Other Camp", "other@camp.com", "+34600000001",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await ApproveLatestSeasonAsync(campB.Id);

        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var requestInCampB = await RequestMemberAsync(campB.Id, userId, TestContext.Current.CancellationToken);

        // A lead of camp A tries to reject a member belonging to camp B.
        var act = () => _service.As(Caller, Guid.NewGuid()).RejectCampMemberAsync(campA.Id, requestInCampB.Id, TestContext.Current.CancellationToken);
        (await act()).ErrorMessage.Should().Be("Camps_Flash_RoleMemberNotFound");

        var memberB = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == requestInCampB.Id, TestContext.Current.CancellationToken);
        memberB.Status.Should().Be(CampMemberStatus.Pending);
    }

    [HumansFact]
    public async Task RemoveCampMemberAsync_CrossCampMemberId_Throws()
    {
        await SeedSettingsAsync();
        var campA = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(campA.Id);
        var campB = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Other Camp", "other@camp.com", "+34600000001",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await ApproveLatestSeasonAsync(campB.Id);

        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var requestInCampB = await RequestMemberAsync(campB.Id, userId, TestContext.Current.CancellationToken);
        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(campB.Id, requestInCampB.Id, TestContext.Current.CancellationToken);

        // A lead of camp A tries to remove an active member belonging to camp B.
        var act = () => _service.As(Caller, Guid.NewGuid()).RemoveCampMemberAsync(campA.Id, requestInCampB.Id, TestContext.Current.CancellationToken);
        (await act()).ErrorMessage.Should().Be("Camps_Flash_RoleMemberNotFound");

        var memberB = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == requestInCampB.Id, TestContext.Current.CancellationToken);
        memberB.Status.Should().Be(CampMemberStatus.Active);
    }

    [HumansFact]
    public async Task RejectCampMemberAsync_PendingRequest_RemovesWithNotice()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).RejectCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Removed);
        member.RemovedAt.Should().NotBeNull();

        await Notifier.Received(1).SendAsync(
            CampsNotificationSources.CampMembershipRejected,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == userId),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RejectCampMemberAsync_AllowsReRequest()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var first = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        await _service.As(Caller, Guid.NewGuid()).RejectCampMemberAsync(camp.Id, first.Id, TestContext.Current.CancellationToken);

        var second = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);

        second.Status.Should().Be(CampMemberStatus.Pending);
        second.Id.Should().NotBe(first.Id);
    }

    [HumansFact]
    public async Task WithdrawCampMembershipRequestAsync_Self_SetsRemoved()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);

        await _service.As(Caller, userId).WithdrawCampMembershipRequestAsync(request.Id, TestContext.Current.CancellationToken);

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Removed);
    }

    [HumansFact]
    public async Task WithdrawCampMembershipRequestAsync_OtherUser_Throws()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);

        var act = () => _service.As(Caller, Guid.NewGuid()).WithdrawCampMembershipRequestAsync(request.Id, TestContext.Current.CancellationToken);
        (await act()).ErrorMessage.Should().Be("Camps_Flash_RoleMemberNotFound");
    }

    [HumansFact]
    public async Task SelfMembershipRuleFailures_ReturnResourceKeysWithoutChangingStatus()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);

        var wrongUser = await _service.As(Caller, Guid.NewGuid()).LeaveCampAsync(request.Id, TestContext.Current.CancellationToken);
        wrongUser.Succeeded.Should().BeFalse();
        wrongUser.ErrorMessage.Should().Be("Camps_Flash_RoleMemberNotFound");
        var pending = await _service.As(Caller, userId).LeaveCampAsync(request.Id, TestContext.Current.CancellationToken);
        pending.Succeeded.Should().BeFalse();
        pending.ErrorMessage.Should().Be("Camps_Flash_LeaveRequiresActive");
        (await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken))
            .Status.Should().Be(CampMemberStatus.Pending);

        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);
        var withdraw = () => _service.As(Caller, userId).WithdrawCampMembershipRequestAsync(request.Id, TestContext.Current.CancellationToken);
        (await withdraw()).ErrorMessage.Should().Be("Camps_Flash_WithdrawRequiresPending");
        (await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken))
            .Status.Should().Be(CampMemberStatus.Active);
    }

    [HumansFact]
    public async Task LeaveCampAsync_ActiveMember_SetsRemoved()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        var result = await _service.As(Caller, userId).LeaveCampAsync(request.Id, TestContext.Current.CancellationToken);

        result.Succeeded.Should().BeTrue();

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Removed);
    }

    [HumansFact]
    public async Task RemoveCampMemberAsync_ActiveMember_SetsRemoved()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        await _service.As(Caller, Guid.NewGuid()).RemoveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Removed);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemberShortcut_InvalidPerson_DoesNotCreateMembershipOrRole(bool assignRole)
    {
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "invalid-person" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var userId = Guid.NewGuid();
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        if (assignRole)
            (await _service.As(Caller, TestActorId).AddMemberWithRoleAsync(camp.Id, Guid.NewGuid(), userId)).Should().Be(AssignCampRoleOutcome.MemberNotFound);
        else
            (await _service.As(Caller, TestActorId).AddCampMemberToActiveSeasonAsync(camp.Id, userId)).Should().Be(AddCampMemberOutcome.InvalidUser);

        (await CampsDb.CampMembers.CountAsync()).Should().Be(0);
        await _campRoleService.DidNotReceive().AssignAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemberShortcut_MergeAlias_CreatesOnlySurvivorMembership(bool assignRole)
    {
        var service = CreateRoleAssigningService();
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "merged-person" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();
        var sourceId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        // A live Bare account is allowed; admission state is not a new membership restriction.
        _userService.GetUserInfoAsync(sourceId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = survivorId }, [], [], null)));

        var roleId = (await SeedRegularDefinitionAsync()).Id;
        if (assignRole)
            (await service.As(Caller, TestActorId).AddMemberWithRoleAsync(camp.Id, roleId, sourceId)).Should().Be(AssignCampRoleOutcome.Assigned);
        else
            (await service.As(Caller, TestActorId).AddCampMemberToActiveSeasonAsync(camp.Id, sourceId)).Should().Be(AddCampMemberOutcome.Added);

        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync();
        member.UserId.Should().Be(survivorId);
        member.ConfirmedByUserId.Should().Be(TestActorId);
        await AuditLog.Received(1).LogAsync(CampsAuditActions.CampMemberAddedByLead, nameof(CampMember), member.Id,
            Arg.Any<string>(), TestActorId, survivorId, nameof(User));
    }

    [HumansTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task LeadMemberShortcuts_Event_UsesItsOpenSeason(
        bool assignRole, bool hasActiveEventSeason, bool selectFutureEvent)
    {
        var service = CreateRoleAssigningService();
        Guid? eventSettingsId = selectFutureEvent ? Event2027.Id : null;
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "continuing-camp" };
        var current = new CampSeason
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            Year = 2026,
            EventSettingsId = Event2026.Id,
            Status = CampSeasonStatus.Full
        };
        var future = new CampSeason
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            Year = 2027,
            EventSettingsId = Event2027.Id,
            Status = CampSeasonStatus.Full
        };
        CampsDb.Camps.Add(camp);
        await CampsDb.CampSeasons.AddRangeAsync([
            new CampSeason
            {
                Id = Guid.NewGuid(), CampId = camp.Id, Year = 2025, EventSettingsId = Event2025.Id, Status = CampSeasonStatus.Active
            },
            future]);
        if (hasActiveEventSeason) CampsDb.CampSeasons.Add(current);
        await SaveAllAsync();
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        var roleId = (await SeedRegularDefinitionAsync()).Id;

        if (assignRole)
            (await service.As(Caller, TestActorId).AddMemberWithRoleAsync(camp.Id, roleId, userId, eventSettingsId: eventSettingsId))
                .Should().Be(hasActiveEventSeason ? AssignCampRoleOutcome.Assigned : AssignCampRoleOutcome.SeasonNotFound);
        else
            (await service.As(Caller, TestActorId).AddCampMemberToActiveSeasonAsync(camp.Id, userId, eventSettingsId: eventSettingsId))
                .Should().Be(hasActiveEventSeason ? AddCampMemberOutcome.Added : AddCampMemberOutcome.NoActiveSeason);

        var members = await CampsDb.CampMembers.AsNoTracking().ToListAsync();
        if (hasActiveEventSeason)
        {
            var expectedSeason = selectFutureEvent ? future : current;
            members.Should().ContainSingle().Which.CampSeasonId.Should().Be(expectedSeason.Id);
            var assignments = await CampsDb.CampRoleAssignments.AsNoTracking().ToListAsync();
            assignments.Should().HaveCount(assignRole ? 1 : 0);
            if (assignRole) assignments.Single().CampSeasonId.Should().Be(expectedSeason.Id);
        }
        else
        {
            members.Should().BeEmpty();
            (await CampsDb.CampRoleAssignments.CountAsync()).Should().Be(0);
            AuditLog.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansFact]
    public async Task AddMemberWithRole_NewMember_CreatesAssignsAudits()
    {
        var service = CreateRoleAssigningService();
        // Seed a camp + season + a target user
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "test-camp" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var targetUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(targetUserId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = targetUserId }, [], [], null)));
        var actorUserId = Guid.NewGuid();
        var roleDefinitionId = (await SeedRegularDefinitionAsync()).Id;
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        var result = await service.As(Caller, actorUserId).AddMemberWithRoleAsync(
            camp.Id, roleDefinitionId, targetUserId);

        result.Should().Be(AssignCampRoleOutcome.Assigned);
        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == targetUserId);
        var memberId = member.Id;
        memberId.Should().NotBe(Guid.Empty);
        member.CampSeasonId.Should().Be(season.Id);
        member.Status.Should().Be(CampMemberStatus.Active);
        member.ConfirmedByUserId.Should().Be(actorUserId);

        (await CampsDb.CampRoleAssignments.AsNoTracking().SingleAsync())
            .CampMemberId.Should().Be(memberId);

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampMemberAddedByLead,
            nameof(CampMember), memberId,
            Arg.Any<string>(), actorUserId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddCampMemberToActiveSeason_Valid_CreatesWithAudit()
    {
        var service = CreateRoleAssigningService();
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "active-add-camp" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var targetUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(targetUserId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = targetUserId }, [], [], null)));
        var actorUserId = Guid.NewGuid();
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        var result = await service.As(Caller, actorUserId).AddCampMemberToActiveSeasonAsync(camp.Id, targetUserId);

        result.Should().Be(AddCampMemberOutcome.Added);
        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == targetUserId);
        member.CampSeasonId.Should().Be(season.Id);
        member.UserId.Should().Be(targetUserId);
        member.Status.Should().Be(CampMemberStatus.Active);
        member.ConfirmedByUserId.Should().Be(actorUserId);

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampMemberAddedByLead,
            nameof(CampMember), member.Id,
            Arg.Any<string>(), actorUserId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddCampMemberToActiveSeason_FullSeason_StillAdds()
    {
        var service = CreateRoleAssigningService();
        // Full is informational only — camp management must keep
        // working on a Full season, so this must still succeed.
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "full-add-camp" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Full };
        var targetUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(targetUserId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = targetUserId }, [], [], null)));
        var actorUserId = Guid.NewGuid();
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        var result = await service.As(Caller, actorUserId).AddCampMemberToActiveSeasonAsync(camp.Id, targetUserId);

        result.Should().Be(AddCampMemberOutcome.Added);
    }

    [HumansFact]
    public async Task AddMemberWithRole_FullSeason_StillAssigns()
    {
        var service = CreateRoleAssigningService();
        // Full is informational only — camp management must keep
        // working on a Full season, so this must still succeed.
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "full-role-camp" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Full };
        var targetUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(targetUserId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = targetUserId }, [], [], null)));
        var actorUserId = Guid.NewGuid();
        var roleDefinitionId = (await SeedRegularDefinitionAsync()).Id;
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        var result = await service.As(Caller, actorUserId).AddMemberWithRoleAsync(
            camp.Id, roleDefinitionId, targetUserId);

        result.Should().Be(AssignCampRoleOutcome.Assigned);
    }

    [HumansFact]
    public async Task AddMemberWithRole_ExistingMember_ReusedWithoutAudit()
    {
        var service = CreateRoleAssigningService();
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "test-camp-2" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = userId }, [], [], null)));
        var existing = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = userId,
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
            ConfirmedAt = Clock.GetCurrentInstant(),
            ConfirmedByUserId = Guid.NewGuid(),
        };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        CampsDb.CampMembers.Add(existing);
        await SaveAllAsync();

        var actorUserId = Guid.NewGuid();
        var roleDefinitionId = (await SeedRegularDefinitionAsync()).Id;

        var result = await service.As(Caller, actorUserId).AddMemberWithRoleAsync(
            camp.Id, roleDefinitionId, userId);

        result.Should().Be(AssignCampRoleOutcome.Assigned);
        (await CampsDb.CampRoleAssignments.AsNoTracking().SingleAsync())
            .CampMemberId.Should().Be(existing.Id);
        // No new audit log for an already-active member.
        await AuditLog.DidNotReceive().LogAsync(
            CampsAuditActions.CampMemberAddedByLead, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddMemberWithRole_Always_UsesActiveSeason()
    {
        var service = CreateRoleAssigningService();
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "active-camp" };
        var inactiveSeason = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2025, EventSettingsId = EventId(2025), Status = CampSeasonStatus.Pending };
        var activeSeason = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var targetUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(targetUserId, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserInfo.Create(new User { Id = targetUserId }, [], [], null)));
        var actorUserId = Guid.NewGuid();
        var roleDefinitionId = (await SeedRegularDefinitionAsync()).Id;
        CampsDb.Camps.Add(camp);
        await CampsDb.CampSeasons.AddRangeAsync(inactiveSeason, activeSeason);
        await SaveAllAsync();

        var result = await service.As(Caller, actorUserId).AddMemberWithRoleAsync(
            camp.Id, roleDefinitionId, targetUserId);

        result.Should().Be(AssignCampRoleOutcome.Assigned);
        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == targetUserId);
        member.CampSeasonId.Should().Be(activeSeason.Id);
        (await CampsDb.CampRoleAssignments.AsNoTracking().SingleAsync())
            .CampMemberId.Should().Be(member.Id);
    }

    [HumansFact]
    public async Task AddMemberWithRole_NoActiveSeason_CreatesNoMember()
    {
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "inactive-camp" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Pending };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();

        var result = await _service.As(Caller, Guid.NewGuid()).AddMemberWithRoleAsync(
            camp.Id, Guid.NewGuid(), Guid.NewGuid());

        result.Should().Be(AssignCampRoleOutcome.SeasonNotFound);
        (await CampsDb.CampMembers.CountAsync()).Should().Be(0);
    }

    private CampService CreateRoleAssigningService(IDbContextFactory<CampsDbContext>? factory = null)
    {
        var repo = new CampRepository(factory ?? CampsDbFactory);
        var access = Substitute.For<ICampRoleCampAccess>();
        access.GetCampMemberStatusAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var lookup = await repo.GetMemberLookupAsync(call.Arg<Guid>(), call.Arg<CancellationToken>());
            return lookup is { } row ? new CampMemberLookup(row.CampSeasonId, row.UserId, row.Status) : null;
        });
        var roles = new CampRoleService(repo, access, CampCaller, _userService,
            AuditLog, Notifier, Options.Create(new GoogleWorkspaceOptions()), Clock, NullLogger<CampRoleService>.Instance);
        return new CampService(repo, AuditLog, Substitute.For<ISystemTeamSync>(), _fileStorage, Notifier,
            new Lazy<ICampRoleAssignment>(() => roles), new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService, CampCaller, Clock,
            NullLogger<CampService>.Instance);
    }

    [HumansTheory]
    [InlineData(nameof(AssignCampRoleOutcome.RoleNotFound))]
    [InlineData(nameof(AssignCampRoleOutcome.RoleDeactivated))]
    [InlineData(nameof(AssignCampRoleOutcome.SlotCapReached))]
    public async Task AddMemberWithRole_RoleRefused_CreatesNoMember(string refusal)
    {
        var expected = Enum.Parse<AssignCampRoleOutcome>(refusal);
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "refused-role" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(UserInfoFixtures.FromUser(new User { Id = userId }));
        var definition = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            Name = "Safety",
            SlotCount = expected == AssignCampRoleOutcome.SlotCapReached ? 0 : 1,
            DeactivatedAt = expected == AssignCampRoleOutcome.RoleDeactivated ? Clock.GetCurrentInstant() : null,
        };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        if (expected != AssignCampRoleOutcome.RoleNotFound) CampsDb.CampRoleDefinitions.Add(definition);
        await SaveAllAsync();

        var outcome = await CreateRoleAssigningService().As(Caller, TestActorId).AddMemberWithRoleAsync(
            camp.Id, definition.Id, userId);

        outcome.Should().Be(expected);
        (await CampsDb.CampMembers.CountAsync()).Should().Be(0);
        (await CampsDb.CampRoleAssignments.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AddMemberWithRole_Success_CommitsTogether(bool pendingMember, bool failSave)
    {
        var factory = new TestDbContextFactory<CampsDbContext>(new DbContextOptionsBuilder<CampsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new RejectRoleAssignmentSave(failSave))
            .Options);
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "atomic-role" };
        var season = new CampSeason
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            Year = 2026,
            EventSettingsId = Event2026.Id,
            Status = CampSeasonStatus.Active,
        };
        var userId = Guid.NewGuid();
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = userId,
            Status = CampMemberStatus.Pending,
            RequestedAt = Clock.GetCurrentInstant(),
        };
        var definition = new CampRoleDefinition { Id = Guid.NewGuid(), Name = "Safety", SlotCount = 1 };
        await using (var seed = await factory.CreateDbContextAsync())
        {
            seed.Camps.Add(camp);
            seed.CampSeasons.Add(season);
            seed.CampRoleDefinitions.Add(definition);
            if (pendingMember) seed.CampMembers.Add(member);
            await seed.SaveChangesAsync();
        }
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfoFixtures.FromUser(new User { Id = userId }));
        var service = CreateRoleAssigningService(factory);

        var assign = () => service.As(Caller, TestActorId).AddMemberWithRoleAsync(camp.Id, definition.Id, userId);

        if (failSave)
        {
            await assign.Should().ThrowAsync<InvalidOperationException>().WithMessage("Role assignment save failed");
            await using var verify = await factory.CreateDbContextAsync();
            var saved = await verify.CampMembers.SingleOrDefaultAsync();
            if (pendingMember) saved!.Status.Should().Be(CampMemberStatus.Pending);
            else saved.Should().BeNull();
            (await verify.CampRoleAssignments.CountAsync()).Should().Be(0);
            AuditLog.ReceivedCalls().Should().BeEmpty();
            Notifier.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            (await assign()).Should().Be(AssignCampRoleOutcome.Assigned);
            await using var verify = await factory.CreateDbContextAsync();
            var saved = await verify.CampMembers.SingleAsync();
            saved.Status.Should().Be(CampMemberStatus.Active);
            saved.UserId.Should().Be(userId);
            saved.ConfirmedByUserId.Should().Be(TestActorId);
            if (pendingMember) saved.Id.Should().Be(member.Id);
            (await verify.CampRoleAssignments.SingleAsync()).CampMemberId.Should().Be(saved.Id);
            await AuditLog.Received(1).LogAsync(CampsAuditActions.CampMemberAddedByLead, nameof(CampMember), saved.Id,
                "Lead added human as active camp member.", TestActorId, userId, nameof(User));
            await AuditLog.Received(1).LogAsync(CampsAuditActions.CampRoleAssigned, nameof(CampRoleAssignment),
                Arg.Any<Guid>(), Arg.Any<string>(), TestActorId, saved.Id, nameof(CampMember));
        }
    }

    private sealed class RejectRoleAssignmentSave(bool reject) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (reject && eventData.Context?.ChangeTracker.Entries<CampRoleAssignment>()
                .Any(entry => entry.State == EntityState.Added) == true)
                throw new InvalidOperationException("Role assignment save failed");
            return ValueTask.FromResult(result);
        }
    }

    [HumansFact]
    public async Task RemoveCampMember_SaveFails_KeepsRoles()
    {
        var factory = new TestDbContextFactory<CampsDbContext>(new DbContextOptionsBuilder<CampsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new RejectMemberRemovalSave())
            .Options);
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "failed-removal" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
        };
        var definition = new CampRoleDefinition { Id = Guid.NewGuid(), Name = "Safety" };
        var assignment = new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampMemberId = member.Id,
            CampSeasonId = season.Id,
            CampRoleDefinitionId = definition.Id,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = TestActorId,
        };
        await using (var seed = await factory.CreateDbContextAsync())
        {
            seed.Camps.Add(camp);
            seed.CampSeasons.Add(season);
            seed.CampMembers.Add(member);
            seed.CampRoleDefinitions.Add(definition);
            seed.CampRoleAssignments.Add(assignment);
            await seed.SaveChangesAsync();
        }
        var repo = new CampRepository(factory);
        var service = new CampService(repo, AuditLog, Substitute.For<ISystemTeamSync>(), _fileStorage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService), new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService, CampCaller, Clock,
            NullLogger<CampService>.Instance);

        Func<Task> remove = async () => { await service.As(Caller, TestActorId).RemoveCampMemberAsync(camp.Id, member.Id); };

        await remove.Should().ThrowAsync<InvalidOperationException>().WithMessage("Membership save failed");
        await using var verify = await factory.CreateDbContextAsync();
        (await verify.CampMembers.SingleAsync()).Status.Should().Be(CampMemberStatus.Active);
        (await verify.CampRoleAssignments.Select(a => a.Id).ToListAsync()).Should().Equal(assignment.Id);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    private sealed class RejectMemberRemovalSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<CampMember>()
                .Any(entry => entry.State == EntityState.Modified && entry.Entity.Status == CampMemberStatus.Removed) == true)
                throw new InvalidOperationException("Membership save failed");
            return ValueTask.FromResult(result);
        }
    }

    [HumansTheory]
    [InlineData("Leave")]
    [InlineData("Withdraw")]
    [InlineData("Remove")]
    public async Task MemberRemoval_Saved_RemovesOnlyOwnRoles(string operation)
    {
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "member-cascade" };
        var season = new CampSeason { Id = Guid.NewGuid(), CampId = camp.Id, Year = 2026, EventSettingsId = EventId(2026), Status = CampSeasonStatus.Active };
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = Guid.NewGuid(),
            Status = string.Equals(operation, "Withdraw", StringComparison.Ordinal) ? CampMemberStatus.Pending : CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
        };
        var otherMember = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
        };
        var definition = new CampRoleDefinition { Id = Guid.NewGuid(), Name = "Safety" };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        CampsDb.CampMembers.AddRange(member, otherMember);
        CampsDb.CampRoleDefinitions.Add(definition);
        foreach (var holder in new[] { member, otherMember })
        {
            CampsDb.CampRoleAssignments.Add(new CampRoleAssignment
            {
                Id = Guid.NewGuid(),
                CampMemberId = holder.Id,
                CampSeasonId = season.Id,
                CampRoleDefinitionId = definition.Id,
                AssignedAt = Clock.GetCurrentInstant(),
                AssignedByUserId = TestActorId,
            });
        }
        var secondDefinition = new CampRoleDefinition { Id = Guid.NewGuid(), Name = "LNT" };
        CampsDb.CampRoleDefinitions.Add(secondDefinition);
        CampsDb.CampRoleAssignments.Add(new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampMemberId = member.Id,
            CampSeasonId = season.Id,
            CampRoleDefinitionId = secondDefinition.Id,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = TestActorId,
        });
        await SaveAllAsync();
        var actor = string.Equals(operation, "Remove", StringComparison.Ordinal) ? TestActorId : member.UserId;
        AuditLog.When(a => a.LogAsync(CampsAuditActions.CampRoleUnassigned, nameof(CampMember), member.Id,
            Arg.Any<string>(), actor)).Do(_ =>
            {
                using var saved = CampsDbFactory.CreateDbContext();
                saved.CampMembers.Single(m => m.Id == member.Id).Status.Should().Be(CampMemberStatus.Removed);
                saved.CampRoleAssignments.Any(a => a.CampMemberId == member.Id).Should().BeFalse();
            });

        var result = operation switch
        {
            "Leave" => await _service.As(Caller, member.UserId).LeaveCampAsync(member.Id),
            "Withdraw" => await _service.As(Caller, member.UserId).WithdrawCampMembershipRequestAsync(member.Id),
            _ => await _service.As(Caller, actor).RemoveCampMemberAsync(camp.Id, member.Id),
        };

        result.Succeeded.Should().BeTrue();
        ClearAllTrackers();
        (await CampsDb.CampRoleAssignments.Select(a => a.CampMemberId).ToListAsync()).Should().Equal(otherMember.Id);
        (await CampsDb.CampMembers.SingleAsync(m => m.Id == member.Id)).Status.Should().Be(CampMemberStatus.Removed);
        await AuditLog.Received(1).LogAsync(CampsAuditActions.CampRoleUnassigned, nameof(CampMember), member.Id,
            "Cascade-removed 2 role assignment(s) for camp member.", actor);
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WithdrawSeasonAsync_NotifiesEachLanguageGroup(bool lookupFailure, bool deliveryFailure)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var englishId = Guid.NewGuid();
        var spanishIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var recipients = spanishIds.Append(englishId).ToArray();
        foreach (var userId in recipients)
        {
            await SeedUserAsync(userId, "Requester");
            await _service.As(Caller, userId).RequestCampMembershipAsync(camp.Id);
            _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
                .Returns(new ValueTask<UserInfo?>(UserInfo.Create(new User
                {
                    Id = userId,
                    PreferredLanguage = userId == englishId ? "en" : "es"
                }, [], [], null)));
        }
        if (lookupFailure)
            _userService.GetUserInfoAsync(englishId, Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<UserInfo?>(new IOException("Language lookup unavailable")));
        var season = camp.Seasons.Single();
        Notifier.ClearReceivedCalls();

        if (deliveryFailure)
            Notifier.SendAsync(CampsNotificationSources.CampMembershipSeasonClosed,
                Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(), Arg.Any<string>(),
                Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new IOException("First language group unavailable")), Task.CompletedTask);

        await _service.As(Caller, TestActorId).WithdrawSeasonAsync(camp.Id, season.Id);

        var notices = Notifier.ReceivedCalls()
            .Where(call => call.GetArguments()[0] is NotificationSourceDefinition source && source == CampsNotificationSources.CampMembershipSeasonClosed)
            .Select(call => call.GetArguments()).ToList();
        notices.Should().HaveCount(2);
        var spanish = notices.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(spanishIds[0]));
        ((IReadOnlyList<Guid>)spanish[4]!).Should().BeEquivalentTo(spanishIds);
        spanish[3].Should().Be($"La temporada {season.Year} de {season.Name} ya no está abierta");
        spanish[5].Should().Be("Tu solicitud pendiente para unirte a este campamento no se revisará porque la temporada fue retirada o rechazada.");
        spanish[6].Should().BeNull();
        spanish[7].Should().BeNull();
        var english = notices.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(englishId));
        ((IReadOnlyList<Guid>)english[4]!).Should().ContainSingle().Which.Should().Be(englishId);
        english[3].Should().Be($"The {season.Year} season for {season.Name} is no longer open");
        english[6].Should().BeNull();
        english[7].Should().BeNull();
        (await CampsDb.CampMembers.AsNoTracking().Where(member => recipients.Contains(member.UserId))
            .Select(member => member.Status).ToListAsync()).Should().OnlyContain(status => status == CampMemberStatus.Pending);
    }

    [HumansFact]
    public async Task WithdrawSeasonAsync_NotifiesPendingRequesters_DoesNotChangeMemberStatus()
    {
        // No auto-withdraw cascade, just a notification: pending rows stay pending.
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Alice");
        var request = await RequestMemberAsync(camp.Id, userId, TestContext.Current.CancellationToken);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id, TestContext.Current.CancellationToken);
        Notifier.ClearReceivedCalls();

        await _service.As(Caller, TestActorId).WithdrawSeasonAsync(camp.Id, season.Id);

        var member = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == request.Id, TestContext.Current.CancellationToken);
        member.Status.Should().Be(CampMemberStatus.Pending);

        await Notifier.Received(1).SendAsync(
            CampsNotificationSources.CampMembershipSeasonClosed,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == userId),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task MarkSeasonFullAsync_ActiveSeason_SetsStatusWithAudit()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        await _service.As(Caller, TestActorId).MarkSeasonFullAsync(camp.Id, season.Id);

        var updated = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        updated.Status.Should().Be(CampSeasonStatus.Full);

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampSeasonStatusChanged,
            nameof(CampSeason), season.Id,
            Arg.Any<string>(), TestActorId, camp.Id, nameof(Camp));
    }

    [HumansTheory]
    [InlineData(CampSeasonStatus.Pending)]
    [InlineData(CampSeasonStatus.Rejected)]
    [InlineData(CampSeasonStatus.Withdrawn)]
    [InlineData(CampSeasonStatus.Full)]
    public async Task MarkSeasonFullAsync_NonActiveSeason_IsRefused(CampSeasonStatus status)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync(s => s.CampId == camp.Id);
        season.Status = status;
        await SaveAllAsync();
        var updatedAt = season.UpdatedAt;
        AuditLog.ClearReceivedCalls();

        var result = await _service.As(Caller, TestActorId).MarkSeasonFullAsync(camp.Id, season.Id);

        result.ErrorKey.Should().Be("Camps_Flash_SeasonFullRequiresActive");
        var stored = await CampsDb.CampSeasons.AsNoTracking().SingleAsync(s => s.Id == season.Id);
        stored.Status.Should().Be(status);
        stored.UpdatedAt.Should().Be(updatedAt);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task MarkSeasonFullAsync_SeasonNotFound_ReturnsRefusal()
    {
        var action = () => _service.As(Caller, TestActorId).MarkSeasonFullAsync(Guid.NewGuid(), Guid.NewGuid());

        (await action()).ErrorKey.Should().Be("Camps_Flash_RoleSeasonNotFound");
    }

    [HumansFact]
    public async Task MarkSeasonFullAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        // Same scoping pattern as ApproveCampMemberAsync/RejectCampMemberAsync/RemoveCampMemberAsync:
        // a caller authorized against a different camp must not be able to flip this season's status.
        var action = () => _service.As(Caller, TestActorId).MarkSeasonFullAsync(Guid.NewGuid(), season.Id);

        (await action()).ErrorKey.Should().Be("Camps_Flash_SeasonWrongCamp");
    }

    [HumansFact]
    public async Task UpdateSeasonAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        var action = () => _service.As(Caller, TestActorId).UpdateSeasonAsync(Guid.NewGuid(), season.Id, MakeSeasonData());

        (await action()).ErrorKey.Should().Be("Camps_Flash_SeasonWrongCamp");
    }

    [HumansTheory]
    [InlineData(CampSeasonStatus.Full)]
    [InlineData(CampSeasonStatus.Rejected)]
    [InlineData(CampSeasonStatus.Withdrawn)]
    public async Task WithdrawSeasonAsync_RefusesClosedStatesWithoutWritesOrAudit(CampSeasonStatus status)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.SingleAsync(s => s.CampId == camp.Id);
        season.Status = status;
        await CampsDb.SaveChangesAsync();
        var before = await CampsDb.CampSeasons.AsNoTracking().SingleAsync(s => s.Id == season.Id);
        AuditLog.ClearReceivedCalls();
        Notifier.ClearReceivedCalls();

        var result = await _service.As(Caller, TestActorId).WithdrawSeasonAsync(camp.Id, season.Id);

        result.ErrorKey.Should().Be("Camps_Flash_SeasonWithdrawRequiresOpen");
        (await CampsDb.CampSeasons.AsNoTracking().SingleAsync(s => s.Id == season.Id)).Should().BeEquivalentTo(before);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task WithdrawSeasonAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        var action = () => _service.As(Caller, TestActorId).WithdrawSeasonAsync(Guid.NewGuid(), season.Id);

        (await action()).ErrorKey.Should().Be("Camps_Flash_SeasonWrongCamp");

        var unchanged = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        unchanged.Status.Should().Be(CampSeasonStatus.Active);
    }

    [HumansFact]
    public async Task ChangeSeasonNameAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);

        var action = () => _service.ChangeSeasonNameAsync(Guid.NewGuid(), season.Id, "Hijacked", actorUserId: TestActorId);

        (await action()).ErrorKey.Should().Be("Camps_Flash_SeasonWrongCamp");
    }

    [HumansFact]
    public async Task UpdateCampAsync_DoesNotConvertDependencyDiagnosticsIntoRefusals()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.AsNoTracking().SingleAsync(s => s.CampId == camp.Id);
        var failure = new InvalidOperationException("Private audit-store diagnostic");
        AuditLog.When(a => a.LogAsync(CampsAuditActions.CampUpdated, Arg.Any<string>(), camp.Id,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()))
            .Do(_ => throw failure);
        var input = new CampUpdateInput(camp.Id, camp.ContactEmail, camp.ContactPhone, null, null,
            false, 1, false, season.Id, season.Name, MakeSeasonData());

        var act = () => _service.As(Caller, TestActorId).UpdateCampAsync(input);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task UpdateCampAsync_SeasonOfAnotherCamp_FailsBeforeAnyWrite()
    {
        // The scoped check inside UpdateSeasonAsync fires after the camp-level fields have
        // committed; UpdateCampAsync must refuse the cross-camp season before its first write,
        // or a failed update leaves the camp partially changed behind an uninvalidated cache.
        await SeedSettingsAsync();
        var campA = await CreateTestCampAsync();
        var campB = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Other Camp", "other@camp.com", "+34600000001",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        var seasonB = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == campB.Id);

        var result = await _service.As(Caller, TestActorId).UpdateCampAsync(
            new CampUpdateInput(
                campA.Id, "hijacked@camp.com", "+34999999999", null, null,
                true, 9, true, seasonB.Id, "Hijacked", MakeSeasonData()));

        result.Succeeded.Should().BeFalse();
        var unchanged = await CampsDb.Camps.AsNoTracking().FirstAsync(c => c.Id == campA.Id);
        unchanged.ContactEmail.Should().Be("test@camp.com",
            because: "no camp-level field may commit when the submitted season belongs to another camp");
        unchanged.TimesAtNowhere.Should().Be(1);
    }

    [HumansFact]
    public async Task ReorderImages_Valid_SavesWithAudit()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "first.jpg", "image/jpeg", 1);
        await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "second.jpg", "image/jpeg", 1);
        var uploaded = await CampsDb.CampImages.AsNoTracking().Where(image => image.CampId == camp.Id)
            .ToDictionaryAsync(image => image.FileName, StringComparer.Ordinal);
        var first = uploaded["first.jpg"];
        var second = uploaded["second.jpg"];
        AuditLog.ClearReceivedCalls();

        await _service.As(Caller, TestActorId).ReorderImagesAsync(camp.Id, [second.Id, first.Id]);

        var saved = await CampsDb.CampImages.AsNoTracking().OrderBy(image => image.SortOrder).ToListAsync();
        saved.Select(image => image.Id).Should().Equal(second.Id, first.Id);
        await AuditLog.Received(1).LogAsync(CampsAuditActions.CampImagesReordered, nameof(Camp), camp.Id,
            $"Requested image display order: {second.Id}, {first.Id}", TestActorId);
    }

    [HumansFact]
    public async Task ReorderImages_SaveFails_WritesNoAudit()
    {
        var repo = Substitute.For<ICampRepository>();
        repo.ReorderImagesAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Save failed")));
        var gallery = new CampService(repo, AuditLog, Substitute.For<ISystemTeamSync>(), _fileStorage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService), new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService, CampCaller, Clock,
            NullLogger<CampService>.Instance);

        var act = () => gallery.As(Caller, TestActorId).ReorderImagesAsync(Guid.NewGuid(), []);

        await act.Should().ThrowAsync<InvalidOperationException>();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, "before")]
    [InlineData(false, "after")]
    [InlineData(false, "audit")]
    [InlineData(false, "verification")]
    [InlineData(true, "before")]
    [InlineData(true, "after")]
    [InlineData(true, "audit")]
    [InlineData(true, "verification")]
    public async Task ImageDeletion_Fails_CleansOnlyUnreferencedFiles(bool deleteCamp, string failureStage)
    {
        var failure = new IOException("Deletion failed");
        var interceptor = new FailImageDeletionSave(failure, string.Equals(failureStage, "before", StringComparison.Ordinal));
        var options = new DbContextOptionsBuilder<CampsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(interceptor).Options;
        var factory = new TestDbContextFactory<CampsDbContext>(options);
        var camp = new Camp { Id = Guid.NewGuid(), Slug = "delete-images" };
        var image = new CampImage { Id = Guid.NewGuid(), CampId = camp.Id, StoragePath = "uploads/camps/photo.jpg" };
        var other = new CampImage { Id = Guid.NewGuid(), CampId = camp.Id, StoragePath = "uploads/camps/other.jpg" };
        await using (var seed = new CampsDbContext(options))
        {
            seed.Camps.Add(camp);
            seed.CampImages.AddRange(image, other);
            await seed.SaveChangesAsync();
        }
        var inner = new CampRepository(factory);
        var repository = Substitute.For<ICampRepository>();
        var campReads = 0;
        var imageReads = 0;
        repository.GetByIdAsync(camp.Id, Arg.Any<CancellationToken>()).Returns(call =>
            ++campReads > 1 && string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<Camp?>(new IOException("Verification unavailable"))
                : inner.GetByIdAsync(camp.Id, call.Arg<CancellationToken>()));
        repository.GetImageForMutationAsync(image.Id, Arg.Any<CancellationToken>()).Returns(call =>
            ++imageReads > 1 && string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<CampImage?>(new IOException("Verification unavailable"))
                : inner.GetImageForMutationAsync(image.Id, call.Arg<CancellationToken>()));
        repository.DeleteCampAsync(camp.Id, Arg.Any<CancellationToken>()).Returns(call => inner.DeleteCampAsync(camp.Id, call.Arg<CancellationToken>()));
        repository.DeleteImageAsync(image.Id, Arg.Any<CancellationToken>()).Returns(call => inner.DeleteImageAsync(image.Id, call.Arg<CancellationToken>()));
        var files = new HashSet<string>(StringComparer.Ordinal) { image.StoragePath, other.StoragePath };
        var storage = Substitute.For<IFileStorage>();
        storage.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            files.Remove(call.Arg<string>());
            return Task.CompletedTask;
        });
        if (string.Equals(failureStage, "audit", StringComparison.Ordinal))
            AuditLog.LogAsync(deleteCamp ? CampsAuditActions.CampDeleted : CampsAuditActions.CampImageDeleted,
                Arg.Any<string>(), deleteCamp ? camp.Id : image.Id, Arg.Any<string>(), TestActorId,
                Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(Task.FromException(failure));
        interceptor.Armed = failureStage is "before" or "after" or "verification";
        var service = new CampService(repository, AuditLog, Substitute.For<ISystemTeamSync>(), storage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService), new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService,
            CampCaller, Clock, NullLogger<CampService>.Instance);

        Func<Task> action = async () =>
        {
            if (deleteCamp) await service.As(Caller, TestActorId).DeleteCampAsync(camp.Id);
            else await service.As(Caller, TestActorId).DeleteImageAsync(camp.Id, image.Id);
        };
        (await action.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        if (failureStage is "before" or "verification")
            files.Should().BeEquivalentTo([image.StoragePath, other.StoragePath]);
        else if (deleteCamp)
            files.Should().BeEmpty();
        else
            files.Should().BeEquivalentTo([other.StoragePath]);
        await using var verify = new CampsDbContext(options);
        var stillPresent = deleteCamp
            ? await verify.Camps.AnyAsync(c => c.Id == camp.Id)
            : await verify.CampImages.AnyAsync(i => i.Id == image.Id);
        stillPresent.Should().Be(string.Equals(failureStage, "before", StringComparison.Ordinal));
    }

    private sealed class FailImageDeletionSave(Exception failure, bool beforeCommit) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => Armed && beforeCommit ? throw failure : ValueTask.FromResult(result);
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
            => Armed && !beforeCommit ? throw failure : ValueTask.FromResult(result);
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ImageCleanup_Deletion_RunsAfterCommit(
        bool deleteCamp, bool storageFails)
    {
        var camp = await CreateTestCampAsync();
        var image = new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            StoragePath = "uploads/camps/test/photo.jpg",
            UploadedAt = Clock.GetCurrentInstant()
        };
        CampsDb.CampImages.Add(image);
        await SaveAllAsync();
        var action = deleteCamp ? CampsAuditActions.CampDeleted : CampsAuditActions.CampImageDeleted;
        var entityId = deleteCamp ? camp.Id : image.Id;
        using var cancellation = new CancellationTokenSource();
        var storage = Substitute.For<IFileStorage>();
        var auditBeforeCleanup = false;
        var cleanupFinished = false;
        storage.DeleteAsync(image.StoragePath, Arg.Any<CancellationToken>()).Returns(async call =>
        {
            auditBeforeCleanup = AuditLog.ReceivedCalls().Any(c =>
                string.Equals(c.GetMethodInfo().Name, nameof(IAuditLogService.LogAsync), StringComparison.Ordinal)
                && Equals(c.GetArguments()[0], action) && Equals(c.GetArguments()[2], entityId));
            await cancellation.CancelAsync();
            call.ArgAt<CancellationToken>(1).ThrowIfCancellationRequested();
            cleanupFinished = true;
            if (storageFails) throw new IOException("Storage unavailable");
        });
        var service = new CampService(
            new CampRepository(CampsDbFactory), AuditLog, Substitute.For<ISystemTeamSync>(), storage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService),
            new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService,
            CampCaller, Clock, NullLogger<CampService>.Instance);

        if (deleteCamp)
            await service.As(Caller, TestActorId).DeleteCampAsync(camp.Id, cancellation.Token);
        else
            await service.As(Caller, TestActorId).DeleteImageAsync(camp.Id, image.Id, cancellation.Token);

        auditBeforeCleanup.Should().BeTrue();
        cleanupFinished.Should().BeTrue();
        await storage.Received(1).DeleteAsync(image.StoragePath, CancellationToken.None);
        // InMemory does not execute the database's image FK cascade on whole-camp deletion.
        if (!deleteCamp)
            (await CampsDb.CampImages.AsNoTracking().AnyAsync(i => i.Id == image.Id)).Should().BeFalse();
        (await CampsDb.Camps.AsNoTracking().AnyAsync(c => c.Id == camp.Id)).Should().Be(!deleteCamp);
    }

    [HumansTheory]
    [InlineData(false, "Camps_Flash_CampNotFound")]
    [InlineData(true, "Camps_Flash_ImageNotFound")]
    public async Task LeadDeletion_MissingRecord_ReturnsRefusal(bool image, string key)
    {
        Func<Task<CampUpdateResult>> act = image
            ? () => _service.As(Caller, TestActorId).DeleteImageAsync(Guid.NewGuid(), Guid.NewGuid())
            : () => _service.As(Caller, TestActorId).RemoveHistoricalNameAsync(Guid.NewGuid(), Guid.NewGuid());
        (await act()).ErrorKey.Should().Be(key);
        _fileStorage.Files.Should().BeEmpty();
    }

    [HumansFact]
    public async Task DeleteImageAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        await using var imageStream = new MemoryStream([1, 2, 3, 4]);
        var upload = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, imageStream, "camp.jpg", "image/jpeg", imageStream.Length);
        upload.Succeeded.Should().BeTrue();

        var image = await CampsDb.CampImages.AsNoTracking().SingleAsync(i => i.CampId == camp.Id);
        var action = () => _service.As(Caller, TestActorId).DeleteImageAsync(Guid.NewGuid(), image.Id);

        (await action()).ErrorKey.Should().Be("Camps_Flash_ImageWrongCamp");

        var stillThere = await CampsDb.CampImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == image.Id);
        stillThere.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData("no-row")]
    [InlineData("committed")]
    [InlineData("verification-failure")]
    public async Task ImageMetadataWrite_Fails_CleansOnlyUnreferencedUpload(string failure)
    {
        var repo = Substitute.For<ICampRepository>();
        CampImage? committed = null;
        var original = new IOException("Image metadata write failed");
        repo.AddImageAsync(Arg.Any<CampImage>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (string.Equals(failure, "committed", StringComparison.Ordinal))
                committed = call.Arg<CampImage>();
            return Task.FromException(original);
        });
        repo.GetImageForMutationAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ =>
            string.Equals(failure, "verification-failure", StringComparison.Ordinal)
                ? Task.FromException<CampImage?>(new IOException("Cannot verify metadata"))
                : Task.FromResult(committed));
        var service = new CampService(
            repo, AuditLog, Substitute.For<ISystemTeamSync>(), _fileStorage, Notifier,
            new Lazy<ICampRoleAssignment>(() => _campRoleService),
            new Lazy<IEnumerable<ICampDeletionListener>>(() => [_deletionListener]),
            _userService, Substitute.For<Humans.Tickets.Contracts.ITicketService>(), _settingsService,
            CampCaller, Clock, NullLogger<CampService>.Instance);
        await using var image = new MemoryStream([1, 2, 3]);

        var act = () => service.As(Caller, TestActorId).UploadImageAsync(Guid.NewGuid(), image, "camp.png", "image/png", image.Length);

        var thrown = await act.Should().ThrowAsync<IOException>();
        thrown.Which.Should().BeSameAs(original);
        if (string.Equals(failure, "no-row", StringComparison.Ordinal))
            _fileStorage.Files.Should().BeEmpty();
        else
            _fileStorage.Files.Should().ContainSingle().Which.Value.Should().Equal(1, 2, 3);
    }

    [HumansFact]
    public async Task UploadImageAsync_RejectsOverlongFilenameBeforeWriting()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var fileName = new string('a', 253) + ".jpg";

        var result = await _service.As(Caller, TestActorId).UploadImageAsync(
            camp.Id, Stream.Null, fileName, "image/jpeg", 1);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Camps_Validation_ImageFilenameLength");
        (await CampsDb.CampImages.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [InlineData("image/gif", "camp.jpg", 1L, "Camps_Validation_ImageType")]
    [InlineData("image/jpeg", "camp.jpg", 10485761L, "Camps_Validation_ImageSize")]
    [InlineData("image/jpeg", "camp.html", 1L, "Camps_Validation_ImageExtension")]
    public async Task UploadImageAsync_InvalidImageReturnsResourceKeyBeforeWriting(
        string contentType, string fileName, long length, string key)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();

        var result = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, fileName, contentType, length);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be(key);
        _fileStorage.Files.Should().BeEmpty();
        (await CampsDb.CampImages.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task UploadImageAsync_AfterDeletingMiddleImage_AppendsAfterSurvivors()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "first.jpg", "image/jpeg", 1);
        await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "middle.jpg", "image/jpeg", 1);
        await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "last.jpg", "image/jpeg", 1);
        var uploaded = await CampsDb.CampImages.AsNoTracking().Where(image => image.CampId == camp.Id)
            .ToDictionaryAsync(image => image.FileName, StringComparer.Ordinal);
        await _service.As(Caller, TestActorId).DeleteImageAsync(camp.Id, uploaded["middle.jpg"].Id);

        var appended = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "appended.jpg", "image/jpeg", 1);

        appended.Succeeded.Should().BeTrue();
        var images = await CampsDb.CampImages.AsNoTracking()
            .Where(i => i.CampId == camp.Id).ToListAsync();
        images.Single(i => i.Id == uploaded["first.jpg"].Id).SortOrder.Should().Be(0);
        images.Single(i => i.Id == uploaded["last.jpg"].Id).SortOrder.Should().Be(2);
        images.Single(i => string.Equals(i.FileName, "appended.jpg", StringComparison.Ordinal)).SortOrder.Should().Be(3);
        _fileStorage.Files.Should().HaveCount(3);
    }

    [HumansFact]
    public async Task UploadImageAsync_FullGalleryReturnsCountResourceKey()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        for (var i = 0; i < 5; i++)
        {
            var accepted = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, $"camp{i}.jpg", "image/jpeg", 1);
            accepted.Succeeded.Should().BeTrue();
        }

        var result = await _service.As(Caller, TestActorId).UploadImageAsync(camp.Id, Stream.Null, "extra.jpg", "image/jpeg", 1);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Camps_Validation_ImageCount");
        _fileStorage.Files.Should().HaveCount(5);
        (await CampsDb.CampImages.CountAsync()).Should().Be(5);
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(257)]
    public async Task AddHistoricalNameAsync_InvalidTrimmedName_DoesNotPersist(int length)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        AuditLog.ClearReceivedCalls();

        var result = await _service.As(Caller, TestActorId).AddHistoricalNameAsync(camp.Id, $"  {new string('a', length)}  ");

        result.ErrorKey.Should().Be(length == 0 ? "Camps_Flash_NameRequired" : "Camps_Validation_HistoricalNameLength");
        (await CampsDb.CampHistoricalNames.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddHistoricalNameAsync_MaximumTrimmedLength_PersistsTrimmedName()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        AuditLog.ClearReceivedCalls();
        var name = new string('a', 256);

        var result = await _service.As(Caller, TestActorId).AddHistoricalNameAsync(camp.Id, $"  {name}  ");

        result.Succeeded.Should().BeTrue();
        var saved = await CampsDb.CampHistoricalNames.SingleAsync();
        saved.Name.Should().Be(name);
        await AuditLog.Received(1).LogAsync(CampsAuditActions.CampHistoricalNameAdded,
            nameof(CampHistoricalName), saved.Id, $"Added historical name '{name}'", TestActorId,
            targetId: camp.Id, targetType: nameof(Camp));
    }

    [HumansTheory]
    [InlineData(0, "Camps_Flash_NameRequired")]
    [InlineData(257, "Camps_Validation_HistoricalNameLength")]
    public async Task CreateCampAsync_InvalidHistoricalName_RefusesBeforeRegistration(int length, string errorKey)
    {
        await SeedSettingsAsync();
        AuditLog.ClearReceivedCalls();

        var result = await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Test Camp", "test@camp.com", "+34600000000",
            null, null, false, 1, MakeSeasonData(), [$"  {new string('a', length)}  "], Event2026.Id);

        result.ErrorKey.Should().Be(errorKey);
        (await CampsDb.Camps.CountAsync()).Should().Be(0);
        (await CampsDb.CampSeasons.CountAsync()).Should().Be(0);
        (await CampsDb.CampHistoricalNames.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RemoveHistoricalName_Removed_AuditsNameWithManager()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await _service.As(Caller, TestActorId).AddHistoricalNameAsync(camp.Id, "Old Name");
        var name = await CampsDb.CampHistoricalNames.SingleAsync();
        AuditLog.ClearReceivedCalls();

        var result = await _service.As(Caller, TestActorId).RemoveHistoricalNameAsync(camp.Id, name.Id);

        result.Succeeded.Should().BeTrue();
        (await CampsDb.CampHistoricalNames.AsNoTracking().AnyAsync()).Should().BeFalse();
        await AuditLog.Received(1).LogAsync(CampsAuditActions.CampHistoricalNameRemoved,
            nameof(CampHistoricalName), name.Id, "Removed historical name 'Old Name'", TestActorId,
            targetId: camp.Id, targetType: nameof(Camp));
    }

    [HumansFact]
    public async Task RemoveHistoricalNameAsync_WrongCamp_ReturnsRefusal()
    {
        await SeedSettingsAsync();
        var campA = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(campA.Id);
        var campB = (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Other Camp", "other@camp.com", "+34600000001",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await _service.As(Caller, TestActorId).AddHistoricalNameAsync(campA.Id, "Old Name");
        var name = await CampsDb.CampHistoricalNames.AsNoTracking().FirstAsync(n => n.CampId == campA.Id);

        AuditLog.ClearReceivedCalls();

        // Scope check resolves the scoped camp's aggregate, so the wrong camp must exist.
        var action = () => _service.As(Caller, TestActorId).RemoveHistoricalNameAsync(campB.Id, name.Id);

        (await action()).ErrorKey.Should().Be("Camps_Flash_HistoricalNameWrongCamp");

        var stillThere = await CampsDb.CampHistoricalNames.AsNoTracking().FirstOrDefaultAsync(n => n.Id == name.Id);
        stillThere.Should().NotBeNull();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_Season_ProjectsMembersWithState()
    {
        await SeedSettingsAsync();
        await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var leadUserId = Guid.NewGuid();
        await SeedUserAsync(leadUserId, "Lead Larry");
        var camp = (await _service.As(Caller, leadUserId).CreateCampAsync("Lead Camp", "lc@camp.com", "+34600000010",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await ApproveLatestSeasonAsync(camp.Id);

        var memberUserId = Guid.NewGuid();
        await SeedUserAsync(memberUserId, "Member Mary");
        var request = await RequestMemberAsync(camp.Id, memberUserId, TestContext.Current.CancellationToken);

        var pendingCamp = (await _service.GetCampsForYearAsync(2026)).Single(c => c.Id == camp.Id);
        pendingCamp.Active.Should().NotBeNull();
        var pendingSeason = pendingCamp.Active!;

        pendingSeason.PendingMembers.Should()
            .ContainSingle(m => m.UserId == memberUserId && m.Id == request.Id);
        pendingCamp.GetMembershipState(memberUserId, Event2026.Id).Status.Should().Be(CampMemberStatusSummary.Pending);

        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, request.Id, TestContext.Current.CancellationToken);

        var activeCamp = (await _service.GetCampsForYearAsync(2026)).Single(c => c.Id == camp.Id);
        activeCamp.Active.Should().NotBeNull();
        var activeSeason = activeCamp.Active!;

        activeSeason.ActiveMembers.Should().Contain(m => m.UserId == memberUserId && m.Id == request.Id);
        activeSeason.ActiveMembers.Should().ContainSingle(m => m.UserId == leadUserId);
        activeCamp.GetMembershipState(memberUserId, Event2026.Id).Status.Should().Be(CampMemberStatusSummary.Active);
        activeCamp.GetMembershipState(memberUserId, Event2026.Id).OpenSeasonYear.Should().Be(2026);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_Closed_ReturnsNoOpenSeason()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();

        var campInfo = (await _service.GetCampsForYearAsync(2026)).Single(c => c.Id == camp.Id);

        campInfo.GetMembershipState(Guid.NewGuid(), Event2026.Id).Status.Should().Be(CampMemberStatusSummary.NoOpenSeason);
    }

    [HumansFact]
    public void GetMembershipState_FuturePendingSeason_UsesActiveEvent()
    {
        var campId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var memberUserId = Guid.NewGuid();
        var requestedAt = Instant.FromUtc(2026, 3, 13, 12, 0);
        var activeSeason = MakeCampSeasonInfo(campId, 2026, CampSeasonStatus.Active) with
        {
            Members =
            [
                new CampSeasonMemberInfo(
                    memberId,
                    memberUserId,
                    CampMemberStatus.Active,
                    requestedAt,
                    HasEarlyEntry: false)
            ]
        };
        var pendingFutureSeason = MakeCampSeasonInfo(campId, 2027, CampSeasonStatus.Pending);
        var campInfo = new CampInfo(
            campId,
            "future-pending",
            "camp@example.com",
            "+34600000010",
            IsSwissCamp: false,
            TimesAtNowhere: 1,
            [activeSeason, pendingFutureSeason]);

        var state = campInfo.GetMembershipState(memberUserId, Event2026.Id);

        state.Status.Should().Be(CampMemberStatusSummary.Active);
        state.OpenSeasonYear.Should().Be(2026);
        state.OpenSeasonId.Should().Be(activeSeason.Id);
        state.CampMemberId.Should().Be(memberId);
    }

    [HumansFact]
    public async Task GetCampsForYearAsync_RetiredLead_OnlyMemberRows()
    {
        // Active members come only from real CampMember rows — no synthesis. The camp
        // creator is a real Active member (+ Camp Lead role assignment) and appears via their own row.
        await SeedSettingsAsync();
        await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        var leadUserId = Guid.NewGuid();
        await SeedUserAsync(leadUserId, "Lead Larry");
        var camp = (await _service.As(Caller, leadUserId).CreateCampAsync("Lead Camp", "lc@camp.com", "+34600000010",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
        await ApproveLatestSeasonAsync(camp.Id);

        var memberUserId = Guid.NewGuid();
        await SeedUserAsync(memberUserId, "Member Mary");
        var req = await RequestMemberAsync(camp.Id, memberUserId, TestContext.Current.CancellationToken);
        await _service.As(Caller, Guid.NewGuid()).ApproveCampMemberAsync(camp.Id, req.Id, TestContext.Current.CancellationToken);

        var projectedCamp = (await _service.GetCampsForYearAsync(2026)).Single(c => c.Id == camp.Id);
        projectedCamp.Active.Should().NotBeNull();
        var members = projectedCamp.Active!.ActiveMembers;

        // Two real Active members: the creator-lead (real row) + the approved member.
        members.Should().HaveCount(2);
        members.Should().Contain(r => r.UserId == memberUserId && r.Id == req.Id);
        var creatorRow = members.Should().ContainSingle(r => r.UserId == leadUserId).Subject;
        creatorRow.Id.Should().NotBe(Guid.Empty);
    }

    [HumansFact]
    public async Task GetCampUserInfoAsync_MemberWithRole_ReturnsBoth()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.CampId == camp.Id);
        var regularDef = await SeedRegularDefinitionAsync();
        var userId = Guid.NewGuid();
        await SeedRoleAssignmentAsync(season.Id, regularDef.Id, userId);

        var info = await _service.GetCampUserInfoAsync(userId);

        info.Season.Should().NotBeNull();
        info.Season!.CampId.Should().Be(camp.Id);
        info.Season.Year.Should().Be(2026);
        info.Roles.Should().ContainSingle().Which.Should().Be((regularDef.Name, regularDef.SortOrder));
    }

    [HumansFact]
    public async Task GetCampUserInfoAsync_NonMember_ReturnsNone()
    {
        await SeedSettingsAsync();
        await CreateTestCampAsync();

        var info = await _service.GetCampUserInfoAsync(Guid.NewGuid());

        info.Season.Should().BeNull();
        info.Roles.Should().BeEmpty();
    }

    [HumansFact]
    public void Resolve_ActiveMember_ReturnsSeasonWithOrderedRoles()
    {
        var userId = Guid.NewGuid();
        var camps = new[] { MakeCampWithMember(2026, userId, CampMemberStatus.Active, ["Camp Lead", "Greeter"]) };

        var info = CampUserInfo.Resolve(camps, Event2026.Id, userId);

        info.Season.Should().NotBeNull();
        info.Season!.Year.Should().Be(2026);
        info.Roles.Should().Equal(("Camp Lead", 0), ("Greeter", 1));
    }

    [HumansFact]
    public void Resolve_MemberOnlyInPriorYearSeason_ReturnsNone()
    {
        // The user's camp last ran in 2025; active year is 2026. Must NOT surface
        // the stale prior-year season just because it's the camp's latest.
        var userId = Guid.NewGuid();
        var camps = new[] { MakeCampWithMember(2025, userId, CampMemberStatus.Active, ["Camp Lead"]) };

        CampUserInfo.Resolve(camps, Event2026.Id, userId).Should().BeSameAs(CampUserInfo.None);
    }

    [HumansFact]
    public void Resolve_PendingMemberInActiveYear_ReturnsNone()
    {
        var userId = Guid.NewGuid();
        var camps = new[] { MakeCampWithMember(2026, userId, CampMemberStatus.Pending, []) };

        CampUserInfo.Resolve(camps, Event2026.Id, userId).Should().BeSameAs(CampUserInfo.None);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GdprExport_MembershipHistory_ExportedThenErased(bool requestArchivedId)
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        var userId = Guid.NewGuid();
        var archivedId = Guid.NewGuid();
        var requestedId = requestArchivedId ? archivedId : userId;
        _userService.GetUserInfoAsync(requestedId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = userId }, [], [], null) with
            { MergedUserIds = [archivedId] }));
        var otherUserId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var now = Clock.GetCurrentInstant();
        var statuses = new[] { CampMemberStatus.Pending, CampMemberStatus.Active, CampMemberStatus.Removed };
        var members = statuses.Select((status, index) =>
        {
            var season = new CampSeason
            {
                Id = Guid.NewGuid(),
                CampId = camp.Id,
                Year = 2023 + index,
                Status = CampSeasonStatus.Withdrawn,
                CreatedAt = now,
                UpdatedAt = now,
            };
            return new CampMember
            {
                Id = Guid.NewGuid(),
                CampSeasonId = season.Id,
                CampSeason = season,
                UserId = userId,
                Status = status,
                RequestedAt = now,
                ConfirmedAt = status == CampMemberStatus.Pending ? null : now,
                ConfirmedByUserId = status == CampMemberStatus.Pending ? null : actorId,
                RemovedAt = status == CampMemberStatus.Removed ? now : null,
                RemovedByUserId = status == CampMemberStatus.Removed ? actorId : null,
                HasEarlyEntry = status == CampMemberStatus.Active,
            };
        }).ToArray();
        await CampsDb.CampMembers.AddRangeAsync(members);
        var otherMember = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = members[0].CampSeasonId,
            UserId = otherUserId,
            Status = CampMemberStatus.Pending,
            RequestedAt = now,
        };
        CampsDb.CampMembers.Add(otherMember);
        await SaveAllAsync();

        var slices = await _service.ContributeForUserAsync(requestedId, CancellationToken.None);
        JsonSerializer.SerializeToElement(slices.Single(x => string.Equals(x.SectionName, CampService.CampRoleAssignments, StringComparison.Ordinal)).Data)
            .GetArrayLength().Should().Be(0, "ordinary memberships need no role assignment");
        var exported = JsonSerializer.SerializeToElement(slices.Single(x => string.Equals(x.SectionName, CampService.CampMemberships, StringComparison.Ordinal)).Data);
        exported.GetArrayLength().Should().Be(3);
        foreach (var member in members)
        {
            var row = exported.EnumerateArray().Single(x => x.GetProperty("Id").GetGuid() == member.Id);
            row.GetProperty("CampSlug").GetString().Should().Be(camp.Slug);
            row.GetProperty("SeasonYear").GetInt32().Should().Be(member.CampSeason.Year);
            row.GetProperty("Status").GetString().Should().Be(member.Status.ToString());
            row.GetProperty("RequestedAt").GetString().Should().Be("2026-03-13T12:00:00Z");
            row.GetProperty("HasEarlyEntry").GetBoolean().Should().Be(member.HasEarlyEntry);
        }
        var removed = exported.EnumerateArray().Single(x => string.Equals(x.GetProperty("Status").GetString(), "Removed", StringComparison.Ordinal));
        removed.GetProperty("ConfirmedByUserId").GetGuid().Should().Be(actorId);
        removed.GetProperty("RemovedByUserId").GetGuid().Should().Be(actorId);
        removed.GetProperty("ConfirmedAt").GetString().Should().Be("2026-03-13T12:00:00Z");
        removed.GetProperty("RemovedAt").GetString().Should().Be("2026-03-13T12:00:00Z");
        CampService.Erasure.Should().ContainKey(CampService.CampMemberships).WhoseValue.Should().BeNull();

        await _service.EraseForUserAsync(userId, CancellationToken.None);

        (await CampsDb.CampMembers.AsNoTracking().AnyAsync(m => m.UserId == userId)).Should().BeFalse();
        (await CampsDb.CampMembers.AsNoTracking().AnyAsync(m => m.Id == otherMember.Id)).Should().BeTrue();
        foreach (var slice in await _service.ContributeForUserAsync(requestedId, CancellationToken.None))
            JsonSerializer.SerializeToElement(slice.Data).GetArrayLength().Should().Be(0);
    }

    private static CampSeasonData MakeSeasonData() => new(
        BlurbLong: "A fun camp for everyone",
        BlurbShort: "Fun camp",
        Languages: "English, Spanish",
        AcceptingMembers: YesNoMaybe.Yes,
        KidsWelcome: YesNoMaybe.Maybe,
        KidsVisiting: KidsVisitingPolicy.DaytimeOnly,
        KidsAreaDescription: null,
        HasPerformanceSpace: PerformanceSpaceStatus.Yes,
        PerformanceTypes: "Music, dance",
        Vibes: [CampVibe.LiveMusic, CampVibe.ChillOut],
        AdultPlayspace: AdultPlayspacePolicy.No,
        MemberCount: 25,
        SpaceRequirement: SpaceSize.Sqm600,
        SoundZone: SoundZone.Yellow,
        ElectricalGrid: ElectricalGrid.Yellow);

    private static CampSeasonInfo MakeCampSeasonInfo(Guid campId, int year, CampSeasonStatus status) =>
        new(
            Guid.NewGuid(),
            campId,
            year,
            NameLockDate: null,
            $"Future Pending {year}",
            "Short blurb",
            "English",
            [CampVibe.ChillOut],
            status,
            YesNoMaybe.Yes,
            YesNoMaybe.Yes,
            AdultPlayspacePolicy.No,
            MemberCount: 10,
            SoundZone.Blue,
            SpaceSize.Sqm600,
            ElectricalGrid.Yellow,
            EeSlotCount: 0,
            EeGrantedCount: 0,
            JoinedMemberCount: 0)
        {
            EventSettingsId = EventId(year),
        };

    [HumansFact]
    public async Task DeclareCampingAsync_MissingTicket_RefusesEveryChoice()
    {
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper) with { EventSettingsId = Event2025.Id }]);
        (await _service.GetMyPlanAsync()).Should().BeNull();
        foreach (var choice in Enum.GetValues<CampingChoice>())
            (await _service.DeclareCampingAsync(Event2026.Id, choice, CampingVisibility.Private, Guid.NewGuid()))
                .Should().Be("Camps_Plans_Ticket");
        (await CampsDb.CampingPlans.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task DeclareCampingAsync_WrongEvent_RejectsStaleForm()
    {
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        (await _service.DeclareCampingAsync(Event2025.Id, CampingChoice.Free, CampingVisibility.Group, null))
            .Should().Be("Camps_Plans_Ticket");
        (await CampsDb.CampingPlans.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task DeclareCampingAsync_UnavailableCamp_PreservesAnswer()
    {
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Free, CampingVisibility.Private, null);

        var error = await _service.DeclareCampingAsync(
            Event2026.Id, CampingChoice.Named, CampingVisibility.Everyone, Guid.NewGuid());

        error.Should().Be("Camps_Plans_Invalid");
        var plan = await _service.GetMyPlanAsync();
        plan!.Choice.Should().Be(CampingChoice.Free);
        plan.Visibility.Should().Be(CampingVisibility.Private);
        (await CampsDb.CampMembers.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task DeclareCampingAsync_NamedCamp_RequiresLeadConfirmation()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        _tickets.GetAllParticipationsAsync().Returns([MakeTicket(camper)]);
        (await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Named, CampingVisibility.Everyone, camp.Id))
            .Should().BeNull();
        (await _service.GetMyPlanAsync())!.Pending.Should().BeTrue();
        var member = await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == camper);
        member.Status.Should().Be(CampMemberStatus.Pending);
        Caller.AsUser(Guid.NewGuid());
        (await _service.GetVisibleCampingAsync()).Should().BeEmpty();
        (await _service.ApproveCampMemberAsync(camp.Id, member.Id)).Succeeded.Should().BeTrue();
        SystemRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        Caller.AsUser(Guid.NewGuid());
        (await _service.GetVisibleCampingAsync())[camper].CampId.Should().Be(camp.Id);
        Caller.AsUser(camper);
        (await _service.GetMyPlanAsync())!.Pending.Should().BeFalse();
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Named, CampingVisibility.Private, camp.Id);
        Caller.AsUser(Guid.NewGuid());
        (await _service.GetVisibleCampingAsync()).Should().BeEmpty();
        (await CampsDb.CampMembers.CountAsync(m => m.UserId == camper)).Should().Be(1);
    }

    [HumansFact]
    public async Task DeclareCampingAsync_ChangedToFree_WithdrawsPendingRequest()
    {
        await SeedSettingsAsync();
        var camp = await CreateTestCampAsync();
        await ApproveLatestSeasonAsync(camp.Id);
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Named, CampingVisibility.Private, camp.Id);
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Free, CampingVisibility.Group, null);
        (await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == camper)).Status
            .Should().Be(CampMemberStatus.Removed);
        (await _service.GetMyPlanAsync())!.Choice.Should().Be(CampingChoice.Free);
    }

    [HumansFact]
    public async Task DeclareCampingAsync_FreeCamper_UsesGrantedPermission()
    {
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        _tickets.GetAllParticipationsAsync().Returns([MakeTicket(camper)]);
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Free, CampingVisibility.Private, null);
        (await CampsDb.CampMembers.CountAsync()).Should().Be(0);
        Caller.AsUser(Guid.NewGuid());
        (await _service.GetVisibleCampingAsync()).Should().BeEmpty();
        Permissions.HasAsync(Section.FreeCampingManage).Returns(true);
        (await _service.GetVisibleCampingAsync())[camper].CampId.Should().BeNull();
        _tickets.GetAllParticipationsAsync().Returns([]);
        (await _service.GetVisibleCampingAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task DeclareCampingAsync_Decline_RemembersPrivateAnswer()
    {
        var camper = Guid.NewGuid();
        Caller.AsUser(camper);
        _tickets.GetParticipationsAsync(camper).Returns([MakeTicket(camper)]);
        await _service.DeclareCampingAsync(Event2026.Id, CampingChoice.Decline, CampingVisibility.Everyone, null);
        var answer = await _service.GetMyPlanAsync();
        answer!.Choice.Should().Be(CampingChoice.Decline);
        answer.Visibility.Should().Be(CampingVisibility.Private);
        var slices = await _service.ContributeForUserAsync(camper, CancellationToken.None);
        var data = slices.Single(s => string.Equals(s.SectionName, CampService.CampingPlans, StringComparison.Ordinal));
        JsonSerializer.SerializeToElement(data.Data)[0].GetProperty("Choice").GetString().Should().Be("Decline");
        await _service.EraseForUserAsync(camper, CancellationToken.None);
        (await _service.GetMyPlanAsync())!.Choice.Should().BeNull();
    }

    [HumansFact]
    public async Task SaveFreeCampingAsync_WithoutPermission_Denies()
    {
        Caller.AsUser(Guid.NewGuid());
        var save = () => _service.SaveFreeCampingAsync(Event2026.Id, null, null, "Guide");
        await save.Should().ThrowAsync<Humans.Base.Authorization.AccessDeniedException>();
        (await CampsDb.CampEventSettings.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("//example.org")]
    [InlineData("http://example.org")]
    [InlineData("https://person@example.org")]
    public async Task SaveFreeCampingAsync_UnsafeLink_Refuses(string link)
    {
        Caller.AsUser(Guid.NewGuid());
        Permissions.HasAsync(Section.FreeCampingManage).Returns(true);
        (await _service.SaveFreeCampingAsync(Event2026.Id, link, null, null)).Should().BeFalse();
        (await _service.SaveFreeCampingAsync(Event2026.Id, null, link, null)).Should().BeFalse();
        (await CampsDb.CampEventSettings.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task SaveFreeCampingAsync_NewEvent_NeverInheritsLinks()
    {
        Caller.AsUser(Guid.NewGuid());
        Permissions.HasAsync(Section.FreeCampingManage).Returns(true);
        (await _service.SaveFreeCampingAsync(Event2026.Id, " https://example.org/water ", null, "Guide"))
            .Should().BeTrue();
        var events = await _service.GetFreeCampingAsync();
        events.Single(e => e.Active).FreeWaterUrl.Should().Be("https://example.org/water");
        events.Single(e => e.EventSettingsId == Event2027.Id).FreeWaterUrl.Should().BeNull();
    }

    [HumansFact]
    public void FilterPlans_Anonymous_SeesNothing()
    {
        var camper = Guid.NewGuid();
        var plan = new CampingPlan
        {
            EventSettingsId = EventId(2026),
            UserId = camper,
            Choice = CampingChoice.Free,
            Visibility = CampingVisibility.Everyone
        };
        CampService.FilterPlans(EventId(2026), null, false, false, [plan], [], [MakeTicket(camper)])
            .Should().BeEmpty();
    }

    [HumansFact]
    public void FilterPlans_FreeCamping_RespectsAudience()
    {
        var viewer = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        var open = Guid.NewGuid();
        var declined = Guid.NewGuid();
        var eventId = EventId(2026);
        CampingPlan MakeFreePlan(Guid user, CampingVisibility visibility) => new()
        {
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Free,
            Visibility = visibility
        };
        var shared = MakeFreePlan(peer, CampingVisibility.Group);
        var unrestricted = MakeFreePlan(open, CampingVisibility.Everyone);
        var personal = MakeFreePlan(hidden, CampingVisibility.Private);
        var mine = MakeFreePlan(viewer, CampingVisibility.Private);
        var skip = new CampingPlan { EventSettingsId = eventId, UserId = declined, Choice = CampingChoice.Decline };
        CampingPlan[] plans = [mine, shared, personal, unrestricted, skip];
        EventParticipationInfo[] tickets = [MakeTicket(viewer), MakeTicket(peer), MakeTicket(hidden), MakeTicket(open), MakeTicket(declined)];

        CampService.FilterPlans(eventId, viewer, false, false, plans, [], tickets)
            .Should().BeEquivalentTo([mine, shared, unrestricted]);
        CampService.FilterPlans(eventId, declined, true, false, plans, [], tickets)
            .Should().BeEquivalentTo([unrestricted]);
        CampService.FilterPlans(eventId, declined, false, true, plans, [], tickets)
            .Should().BeEquivalentTo([mine, shared, personal, unrestricted]);
    }

    [HumansFact]
    public void FilterPlans_OtherEventTicket_DoesNotQualify()
    {
        var viewer = Guid.NewGuid();
        var camper = Guid.NewGuid();
        var mine = new CampingPlan { EventSettingsId = EventId(2026), UserId = viewer, Choice = CampingChoice.Free };
        var shared = new CampingPlan
        {
            EventSettingsId = EventId(2026),
            UserId = camper,
            Choice = CampingChoice.Free,
            Visibility = CampingVisibility.Group
        };

        CampService.FilterPlans(EventId(2026), viewer, false, false, [mine, shared], [],
            [MakeTicket(viewer) with { EventSettingsId = Guid.NewGuid() }, MakeTicket(camper)]).Should().BeEmpty();
    }

    [HumansFact]
    public void FilterPlans_Group_RequiresConfirmationInSameSeason()
    {
        var viewer = Guid.NewGuid();
        var camper = Guid.NewGuid();
        var season = MakeCampWithMember(2026, camper, CampMemberStatus.Active, []).Seasons.Single();
        var member = season.Members.Single();
        var plan = new CampingPlan
        {
            EventSettingsId = EventId(2026),
            UserId = camper,
            Choice = CampingChoice.Named,
            CampMemberId = member.Id,
            Visibility = CampingVisibility.Group
        };
        var pending = new CampSeasonMemberInfo(Guid.NewGuid(), viewer, CampMemberStatus.Pending, default, false);
        var active = pending with { Status = CampMemberStatus.Active };
        var other = MakeCampWithMember(2026, viewer, CampMemberStatus.Active, []).Seasons.Single();

        CampService.FilterPlans(EventId(2026), viewer, false, false, [plan],
            [season with { Members = [member, pending] }, other], [MakeTicket(camper)]).Should().BeEmpty();
        CampService.FilterPlans(EventId(2026), viewer, false, false, [plan],
            [season with { Members = [member, active] }], [MakeTicket(camper)]).Should().ContainSingle();
    }

    [HumansFact]
    public void FilterPlans_Private_OnlyRelevantManagersSeeOthers()
    {
        var lead = Guid.NewGuid();
        var camper = Guid.NewGuid();
        var season = MakeCampWithMember(2026, camper, CampMemberStatus.Active, []).Seasons.Single()
            with
        { LeadUserIds = [lead] };
        var plan = new CampingPlan
        {
            EventSettingsId = EventId(2026),
            UserId = camper,
            Choice = CampingChoice.Named,
            CampMemberId = season.Members.Single().Id
        };
        CampService.FilterPlans(EventId(2026), lead, false, false, [plan], [season], [MakeTicket(camper)])
            .Should().ContainSingle();
        CampService.FilterPlans(EventId(2026), Guid.NewGuid(), false, true, [plan], [season], [MakeTicket(camper)])
            .Should().BeEmpty();
        CampService.FilterPlans(EventId(2026), Guid.NewGuid(), true, false, [plan], [season], [MakeTicket(camper)])
            .Should().ContainSingle();
    }

    [HumansFact]
    public void FilterPlans_PendingOrReplacedConfirmation_StaysHidden()
    {
        var viewer = Guid.NewGuid();
        var camper = Guid.NewGuid();
        var season = MakeCampWithMember(2026, camper, CampMemberStatus.Pending, []).Seasons.Single();
        var plan = new CampingPlan
        {
            EventSettingsId = EventId(2026),
            UserId = camper,
            Choice = CampingChoice.Named,
            CampMemberId = season.Members.Single().Id,
            Visibility = CampingVisibility.Everyone
        };
        CampService.FilterPlans(EventId(2026), viewer, false, false, [plan], [season], [MakeTicket(camper)])
            .Should().BeEmpty();
        var rejoined = season.Members.Single() with { Id = Guid.NewGuid(), Status = CampMemberStatus.Active };
        CampService.FilterPlans(EventId(2026), viewer, false, false, [plan],
            [season with { Members = [rejoined] }], [MakeTicket(camper)]).Should().BeEmpty();
    }

    private static EventParticipationInfo MakeTicket(Guid userId) =>
        new(userId, EventId(2026), 2026, ParticipationStatus.Ticketed, ParticipationSource.TicketSync, null, null);

    private static CampInfo MakeCampWithMember(
        int year, Guid userId, CampMemberStatus status, IReadOnlyList<string> roles)
    {
        var campId = Guid.NewGuid();
        var requestedAt = Instant.FromUtc(year, 3, 1, 0, 0);
        var season = MakeCampSeasonInfo(campId, year, CampSeasonStatus.Active) with
        {
            Members =
            [
                new CampSeasonMemberInfo(
                    Guid.NewGuid(), userId, status, requestedAt, HasEarlyEntry: false)
                {
                    Roles = roles.Select((name, index) => (name, index)).ToList()
                }
            ]
        };
        return new CampInfo(
            campId, "resolve-camp", "camp@example.com", "+34600000010",
            IsSwissCamp: false, TimesAtNowhere: 1, [season]);
    }

    [HumansFact]
    public async Task DeleteCampAsync_TellsDeletionListenersItsSeasons()
    {
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons.FirstAsync(s => s.CampId == camp.Id);

        await _service.As(Caller, TestActorId).DeleteCampAsync(camp.Id);

        await _deletionListener.Received(1).CampSeasonsDeletingAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(season.Id)),
            Arg.Any<CancellationToken>());
        (await CampsDb.Camps.AnyAsync(c => c.Id == camp.Id)).Should().BeFalse();
    }

    private async Task<CampMember> RequestMemberAsync(Guid campId, Guid userId, CancellationToken ct)
    {
        await _service.As(Caller, userId).RequestCampMembershipAsync(campId, ct);
        var eventId = _settingsService.GetActiveEventSettings()!.Id;
        return await CampsDb.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == userId
            && m.CampSeason.CampId == campId && m.CampSeason.EventSettingsId == eventId
            && (m.Status == CampMemberStatus.Pending || m.Status == CampMemberStatus.Active), ct);
    }

    private async Task<Camp> CreateTestCampAsync()
    {
        // Production seeds the Camp Lead special role in every env, so creation
        // produces a role-based lead. Mirror that here (idempotent) so the
        // creator is an Active member + Camp Lead assignment.
        if (!await CampsDb.CampRoleDefinitions.AnyAsync(d => d.SpecialRole == CampSpecialRole.Lead))
        {
            await SeedSpecialDefinitionAsync(CampSpecialRole.Lead);
        }

        return (await _service.As(Caller, Guid.NewGuid()).CreateCampAsync("Test Camp", "test@camp.com", "+34600000000",
            null, null, false, 1, MakeSeasonData(), null, Event2026.Id)).Value!;
    }

    private async Task ApproveLatestSeasonAsync(Guid campId)
    {
        var season = await CampsDb.CampSeasons
            .Where(s => s.CampId == campId)
            .OrderByDescending(s => s.Year)
            .FirstAsync();

        await _service.As(Caller, Guid.NewGuid()).ApproveSeasonAsync(season.Id, null);
    }

    private async Task SeedSettingsAsync()
    {
        if (!await CampsDb.CampSettings.AnyAsync())
        {
            CampsDb.CampSettings.Add(new CampSettings
            {
                Id = Guid.Parse("00000000-0000-0000-0010-000000000001")
            });
            await SaveAllAsync();
        }
        if (!await CampsDb.CampEventSettings.AnyAsync(r => r.EventSettingsId == Event2026.Id))
        {
            CampsDb.CampEventSettings.Add(new CampEventSettings { EventSettingsId = Event2026.Id, RegistrationOpen = true });
            await SaveAllAsync();
        }
    }

    private async Task SeedUserAsync(Guid userId, string displayName)
    {
        Db.Users.Add(new User
        {
            Id = userId,
            UserName = $"{displayName.Replace(" ", string.Empty, StringComparison.Ordinal)}@example.com",
            Email = $"{displayName.Replace(" ", string.Empty, StringComparison.Ordinal)}@example.com",
            DisplayName = displayName
        });

        await SaveAllAsync();
    }

    private async Task<(Guid CampId, Guid SeasonId)> SeedCampWithSeasonAsync()
    {
        var camp = await CreateTestCampAsync();
        var season = await CampsDb.CampSeasons
            .Where(s => s.CampId == camp.Id)
            .OrderByDescending(s => s.Year)
            .FirstAsync();
        return (camp.Id, season.Id);
    }

    private async Task<CampRoleDefinition> SeedSpecialDefinitionAsync(CampSpecialRole specialRole)
    {
        var def = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            Name = $"{specialRole} Test",
            Slug = $"{specialRole.ToString().ToLowerInvariant()}-test-{Guid.NewGuid():N}".Substring(0, 30),
            SlotCount = 2,
            MinimumRequired = 0,
            SortOrder = 0,
            SpecialRole = specialRole,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        CampsDb.CampRoleDefinitions.Add(def);
        await SaveAllAsync();
        return def;
    }

    private async Task<CampRoleDefinition> SeedRegularDefinitionAsync()
    {
        var def = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            Name = $"Regular {Guid.NewGuid():N}".Substring(0, 20),
            Slug = $"regular-{Guid.NewGuid():N}".Substring(0, 20),
            SlotCount = 2,
            MinimumRequired = 0,
            SortOrder = 100,
            SpecialRole = CampSpecialRole.None,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        CampsDb.CampRoleDefinitions.Add(def);
        await SaveAllAsync();
        return def;
    }

    private async Task SeedRoleAssignmentAsync(Guid seasonId, Guid roleDefinitionId, Guid userId)
    {
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = seasonId,
            UserId = userId,
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
            ConfirmedAt = Clock.GetCurrentInstant(),
        };
        CampsDb.CampMembers.Add(member);

        CampsDb.CampRoleAssignments.Add(new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampSeasonId = seasonId,
            CampRoleDefinitionId = roleDefinitionId,
            CampMemberId = member.Id,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = userId,
        });

        await SaveAllAsync();
    }
}
