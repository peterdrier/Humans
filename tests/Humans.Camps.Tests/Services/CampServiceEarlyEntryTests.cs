using AwesomeAssertions;
using Humans.Settings.Contracts;
using Humans.Base.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

using Humans.Teams.Contracts;

namespace Humans.Camps.Tests.Services;

public sealed class CampServiceEarlyEntryTests : CampsTestHarness
{
    private readonly CampService _service;
    private readonly ITicketService _tickets = Substitute.For<ITicketService>();

    public CampServiceEarlyEntryTests()
        : base(Instant.FromUtc(2026, 3, 13, 12, 0))
    {
        var fileStorage = new InMemoryFileStorage();

        var repo = new CampRepository(CampsDbFactory);

        var campRoleService = Substitute.For<ICampRoleAssignment>();

        var userService = Substitute.For<IUserService>();

        var settingsService = Substitute.For<ISettingsService>();
        settingsService.GetActiveEventSettings()
            .Returns(BurnFixtures.Burn(year: 2026));

        _service = new CampService(
            repo,
            AuditLog,
            Substitute.For<ISystemTeamSync>(),
            fileStorage,
            Notifier,
            new Lazy<ICampRoleAssignment>(() => campRoleService),
            new Lazy<IEnumerable<ICampDeletionListener>>(() => []),
            userService,
            _tickets,
            settingsService,
            CampCaller, Clock,
            NullLogger<CampService>.Instance);
    }

    [HumansTheory]
    [Xunit.InlineData(-1, false)]
    [Xunit.InlineData(3, true)]
    [Xunit.InlineData(3, false)]
    [Xunit.InlineData(0, false)]
    public async Task SetCampSeasonEeSlotCountAsync_InvalidCap_IsRefused(int slotCount, bool missing)
    {
        await SeedSettingsAsync();
        var (_, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 3);
        var auditCalls = AuditLog.ReceivedCalls().Count();

        var result = await _service.As(Caller, Guid.NewGuid()).SetCampSeasonEeSlotCountAsync(
            missing ? Guid.NewGuid() : season.Id, slotCount);

        await CampsDb.Entry(season).ReloadAsync();
        if (slotCount < 0 || missing)
        {
            result.Succeeded.Should().BeFalse();
            result.ErrorMessage.Should().Be(missing ? "Camp season not found." : "EE slot count cannot be negative.");
            season.EeSlotCount.Should().Be(3);
            AuditLog.ReceivedCalls().Count().Should().Be(auditCalls);
        }
        else
        {
            result.Succeeded.Should().BeTrue();
            season.EeSlotCount.Should().Be(slotCount);
            AuditLog.ReceivedCalls().Count().Should().Be(auditCalls + (slotCount == 3 ? 0 : 1));
        }
    }

    [HumansFact]
    public async Task SetCampSeasonEeSlotCountAsync_Valid_SetsWithAudit()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync();
        var actor = Guid.NewGuid();

        await _service.As(Caller, actor).SetCampSeasonEeSlotCountAsync(season.Id, 13);

        var reloaded = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        reloaded.EeSlotCount.Should().Be(13);

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampSeasonEeSlotCountChanged,
            nameof(CampSeason), season.Id,
            Arg.Any<string>(), actor,
            camp.Id, nameof(Camp));
    }

    [HumansFact]
    public async Task SetCampSeasonEeSlotCountAsync_BelowGrants_IsAllowed()
    {
        await SeedSettingsAsync();
        var (_, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 10);
        // Seed 5 active members all with HasEarlyEntry=true.
        for (var i = 0; i < 5; i++)
            await SeedActiveMemberWithEarlyEntryAsync(season.Id);

        var actor = Guid.NewGuid();
        await _service.As(Caller, actor).SetCampSeasonEeSlotCountAsync(season.Id, 3);

        var reloaded = await CampsDb.CampSeasons.AsNoTracking().FirstAsync(s => s.Id == season.Id);
        reloaded.EeSlotCount.Should().Be(3);

        // Existing grants persist — no auto-revoke.
        var grantedCount = await CampsDb.CampMembers
            .CountAsync(m => m.CampSeasonId == season.Id
                          && m.HasEarlyEntry
                          && m.Status == CampMemberStatus.Active);
        grantedCount.Should().Be(5);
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
    }

    private async Task<(Camp camp, CampSeason season)> SeedCampWithSeasonAsync(int initialEeSlotCount = 0)
    {
        var camp = new Camp
        {
            Id = Guid.NewGuid(),
            Slug = $"camp-{Guid.NewGuid():N}".Substring(0, 12),
            ContactEmail = "test@camp.com",
            ContactPhone = "+34600000000",
            CreatedByUserId = Guid.NewGuid(),
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        var season = new CampSeason
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            Year = 2026,
            EventSettingsId = Guid.NewGuid(),
            Status = CampSeasonStatus.Active,
            Name = "Test Camp",
            EeSlotCount = initialEeSlotCount,
            BlurbLong = "A fun camp for everyone",
            BlurbShort = "Fun camp",
            Languages = "English, Spanish",
            AcceptingMembers = YesNoMaybe.Yes,
            KidsWelcome = YesNoMaybe.Maybe,
            KidsVisiting = KidsVisitingPolicy.DaytimeOnly,
            HasPerformanceSpace = PerformanceSpaceStatus.Yes,
            PerformanceTypes = "Music, dance",
            Vibes = [CampVibe.LiveMusic, CampVibe.ChillOut],
            AdultPlayspace = AdultPlayspacePolicy.No,
            MemberCount = 25,
            SpaceRequirement = SpaceSize.Sqm600,
            SoundZone = SoundZone.Yellow,
            ElectricalGrid = ElectricalGrid.Yellow,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        CampsDb.Camps.Add(camp);
        CampsDb.CampSeasons.Add(season);
        await SaveAllAsync();
        return (camp, season);
    }

    private async Task<CampMember> SeedActiveMemberWithEarlyEntryAsync(Guid campSeasonId)
    {
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = campSeasonId,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
            ConfirmedAt = Clock.GetCurrentInstant(),
            HasEarlyEntry = true,
        };
        CampsDb.CampMembers.Add(member);
        await SaveAllAsync();
        return member;
    }

    private async Task<CampMember> SeedActiveMemberAsync(Guid campSeasonId)
    {
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = campSeasonId,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Active,
            RequestedAt = Clock.GetCurrentInstant(),
            ConfirmedAt = Clock.GetCurrentInstant(),
            HasEarlyEntry = false,
        };
        CampsDb.CampMembers.Add(member);
        await SaveAllAsync();
        return member;
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_Grant_SetsFlagWithAudit()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberAsync(season.Id);
        var actor = Guid.NewGuid();

        var outcome = await _service.As(Caller, actor).SetEarlyEntryAsync(camp.Id, member.Id, granted: true);

        outcome.Should().Be(SetEarlyEntryOutcome.Success);
        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeTrue();

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampEarlyEntryGranted,
            nameof(CampMember), member.Id,
            Arg.Any<string>(), actor,
            camp.Id, nameof(Camp));
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_Revoke_ClearsFlagWithAudit()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        var actor = Guid.NewGuid();

        var outcome = await _service.As(Caller, actor).SetEarlyEntryAsync(camp.Id, member.Id, granted: false);

        outcome.Should().Be(SetEarlyEntryOutcome.Success);
        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();

        await AuditLog.Received(1).LogAsync(
            CampsAuditActions.CampEarlyEntryRevoked,
            nameof(CampMember), member.Id,
            Arg.Any<string>(), actor,
            camp.Id, nameof(Camp));
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_GrantOverCap_ReturnsSlotCapExceeded()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 2);
        await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        var newMember = await SeedActiveMemberAsync(season.Id);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(camp.Id, newMember.Id, granted: true);

        outcome.Should().Be(SetEarlyEntryOutcome.SlotCapExceeded);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == newMember.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();

        await AuditLog.DidNotReceive().LogAsync(
            CampsAuditActions.CampEarlyEntryGranted,
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_GrantToPending_ReturnsMemberNotActive()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Pending,
            RequestedAt = Clock.GetCurrentInstant(),
        };
        CampsDb.CampMembers.Add(member);
        await SaveAllAsync();

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(camp.Id, member.Id, granted: true);

        outcome.Should().Be(SetEarlyEntryOutcome.MemberNotActive);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_SameValue_ReturnsNoChange()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(camp.Id, member.Id, granted: true);

        outcome.Should().Be(SetEarlyEntryOutcome.NoChange);

        await AuditLog.DidNotReceive().LogAsync(
            CampsAuditActions.CampEarlyEntryGranted,
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_OtherCampMember_ReturnsMemberNotFound()
    {
        await SeedSettingsAsync();
        var (campA, _) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var (_, seasonB) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var memberInB = await SeedActiveMemberAsync(seasonB.Id);

        // Attacker scopes the call to campA but targets campB's member.
        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(
            campA.Id, memberInB.Id, granted: true);

        outcome.Should().Be(SetEarlyEntryOutcome.MemberNotFound);

        var reloaded = await CampsDb.CampMembers.AsNoTracking()
            .FirstAsync(m => m.Id == memberInB.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();
    }

    [HumansFact]
    public async Task RemoveCampMemberAsync_ClearsHasEarlyEntry()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);

        await _service.As(Caller, Guid.NewGuid()).RemoveCampMemberAsync(camp.Id, member.Id);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();
        reloaded.Status.Should().Be(CampMemberStatus.Removed);
    }

    [HumansFact]
    public async Task LeaveCampAsync_ClearsHasEarlyEntry()
    {
        await SeedSettingsAsync();
        var (_, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);

        var result = await _service.As(Caller, member.UserId).LeaveCampAsync(member.Id);

        result.Succeeded.Should().BeTrue();

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();
    }

    // A grant is consumed once its holder is through the gate: it can no longer be revoked
    // or freed by removal/leave.

    private void SetUserParticipation(Guid userId, Guid? eventSettingsId, ParticipationStatus status) =>
        _tickets.GetParticipationsAsync(userId, Arg.Any<CancellationToken>())
            .Returns([new EventParticipationInfo(
                userId, eventSettingsId, 2026, status, ParticipationSource.TicketSync, null, null)]);

    [HumansFact]
    public async Task SetEarlyEntryAsync_RevokeAfterAttending_ReturnsAlreadyEntered()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(member.UserId, season.EventSettingsId, ParticipationStatus.Attended);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(
            camp.Id, member.Id, granted: false);

        outcome.Should().Be(SetEarlyEntryOutcome.MemberAlreadyEntered);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeTrue();

        await AuditLog.DidNotReceive().LogAsync(
            CampsAuditActions.CampEarlyEntryRevoked,
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_RevokeTicketedOnly_Succeeds()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(member.UserId, season.EventSettingsId, ParticipationStatus.Ticketed);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(
            camp.Id, member.Id, granted: false);

        outcome.Should().Be(SetEarlyEntryOutcome.Success);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeFalse();
    }

    [HumansFact]
    public async Task SetEarlyEntryAsync_RevokeOtherEventAttendee_Succeeds()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(member.UserId, Guid.NewGuid(), ParticipationStatus.Attended);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(
            camp.Id, member.Id, granted: false);

        outcome.Should().Be(SetEarlyEntryOutcome.Success);
    }

    [HumansFact]
    public async Task RemoveCampMemberAsync_RetainsHasEarlyEntry_WhenHolderAttended()
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(member.UserId, season.EventSettingsId, ParticipationStatus.Attended);

        await _service.As(Caller, Guid.NewGuid()).RemoveCampMemberAsync(camp.Id, member.Id);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.Status.Should().Be(CampMemberStatus.Removed);
        reloaded.HasEarlyEntry.Should().BeTrue("the consumed slot must keep counting against the cap");
    }

    [HumansFact]
    public async Task LeaveCampAsync_RetainsHasEarlyEntry_WhenHolderAttended()
    {
        await SeedSettingsAsync();
        var (_, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: 5);
        var member = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(member.UserId, season.EventSettingsId, ParticipationStatus.Attended);

        var result = await _service.As(Caller, member.UserId).LeaveCampAsync(member.Id);

        result.Succeeded.Should().BeTrue();

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == member.Id);
        reloaded.HasEarlyEntry.Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData(1, false)]
    [Xunit.InlineData(2, true)]
    public async Task SetEarlyEntryAsync_RemovedAttendedMembers_CountAsUsedSlots(
        int slots, bool hasCapacity)
    {
        await SeedSettingsAsync();
        var (camp, season) = await SeedCampWithSeasonAsync(initialEeSlotCount: slots);
        var entered = await SeedActiveMemberWithEarlyEntryAsync(season.Id);
        SetUserParticipation(entered.UserId, season.EventSettingsId, ParticipationStatus.Attended);

        // The cheat: remove the member who already entered, then try to hand
        // the freed slot to someone else.
        await _service.As(Caller, Guid.NewGuid()).RemoveCampMemberAsync(camp.Id, entered.Id);
        var second = await SeedActiveMemberAsync(season.Id);

        var editData = await _service.GetCampEditDataAsync(camp.Id, season.EventSettingsId);
        editData!.HasEarlyEntryCapacity.Should().Be(hasCapacity);
        var display = await _service.GetCampByIdAsync(camp.Id);
        display!.Seasons.Single().EeGrantedCount.Should().Be(0);
        display.Seasons.Single().Members.Should().NotContain(m => m.Id == entered.Id);

        var outcome = await _service.As(Caller, Guid.NewGuid()).SetEarlyEntryAsync(
            camp.Id, second.Id, granted: true);

        outcome.Should().Be(hasCapacity ? SetEarlyEntryOutcome.Success : SetEarlyEntryOutcome.SlotCapExceeded);

        var reloaded = await CampsDb.CampMembers.AsNoTracking().FirstAsync(m => m.Id == second.Id);
        reloaded.HasEarlyEntry.Should().Be(hasCapacity);
    }
}
