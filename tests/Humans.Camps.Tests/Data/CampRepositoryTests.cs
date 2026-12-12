using System.Transactions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AwesomeAssertions;
using Humans.Base.Enums;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;

namespace Humans.Camps.Tests.Data;

public sealed class CampRepositoryTests : IDisposable
{
    [HumansTheory]
    [Xunit.InlineData("23505", "IX_camp_role_assignments_unique", true)]
    [Xunit.InlineData("23505", "PK_camp_role_assignments", false)]
    [Xunit.InlineData("23503", "IX_camp_role_assignments_unique", false)]
    public async Task Insert_OnlyTreatsExpectedConstraintAsDuplicate(string sqlState, string constraint, bool duplicate)
    {
        var failure = new DbUpdateException("Save failed", new Npgsql.PostgresException(
            "Constraint violation", "ERROR", "ERROR", sqlState, constraintName: constraint));
        var options = new DbContextOptionsBuilder<CampsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new FailedInsert(failure)).Options;
        var repo = new CampRepository(new TestDbContextFactory<CampsDbContext>(options));
        var row = new CampRoleAssignment { Id = Guid.NewGuid(), CampSeasonId = Guid.NewGuid(), CampMemberId = Guid.NewGuid(), CampRoleDefinitionId = Guid.NewGuid() };
        var insert = () => repo.AddAssignmentAsync(row);

        if (duplicate)
            (await insert()).Assigned.Should().BeFalse();
        else
            (await insert.Should().ThrowAsync<DbUpdateException>()).Which.Should().BeSameAs(failure);
    }

    private sealed class FailedInsert(DbUpdateException failure) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) => throw failure;
    }

    private sealed class MergeTransactionProbe(bool failMemberRemoval) : SaveChangesInterceptor
    {
        public List<string?> TransactionIds { get; } = [];
        public TransactionStatus? CompletedStatus { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var transaction = Transaction.Current;
            if (TransactionIds.Count == 0 && transaction is not null)
                transaction.TransactionCompleted += (_, completed) =>
                    CompletedStatus = completed.Transaction!.TransactionInformation.Status;
            TransactionIds.Add(transaction?.TransactionInformation.LocalIdentifier);
            if (failMemberRemoval && TransactionIds.Count == 2)
                throw new IOException("merged member removal failed");
            return ValueTask.FromResult(result);
        }
    }

    private readonly CampsDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly CampRepository _repo;

    public CampRepositoryTests()
    {
        var options = TestDbOptions.InMemory<CampsDbContext>();
        _dbContext = new CampsDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        _repo = new CampRepository(new TestDbContextFactory<CampsDbContext>(options));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [HumansFact]
    public async Task SlugExistsAsync_ReturnsTrue_WhenCampPresent()
    {
        var camp = await SeedCampAsync("test-camp");

        var exists = await _repo.SlugExistsAsync(camp.Slug);

        exists.Should().BeTrue();
    }

    [HumansFact]
    public async Task SlugExistsAsync_ReturnsFalse_WhenNoMatch()
    {
        var exists = await _repo.SlugExistsAsync("no-such-camp");

        exists.Should().BeFalse();
    }

    [HumansFact]
    public async Task CreateCampAsync_PersistsAllAggregateRows()
    {
        var camp = BuildCamp("new-camp");
        var season = BuildSeason(camp.Id, CampSeasonStatus.Pending, 2026);
        var leadDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Lead);
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = Guid.NewGuid(),
            Status = CampMemberStatus.Active,
            RequestedAt = _clock.GetCurrentInstant(),
            ConfirmedAt = _clock.GetCurrentInstant(),
        };
        var assignment = new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            CampRoleDefinitionId = leadDef.Id,
            CampMemberId = member.Id,
            AssignedAt = _clock.GetCurrentInstant(),
            AssignedByUserId = member.UserId,
        };
        var history = new List<CampHistoricalName>
        {
            new()
            {
                Id = Guid.NewGuid(),
                CampId = camp.Id,
                Name = "Old Name",
                Source = CampNameSource.Manual,
                CreatedAt = _clock.GetCurrentInstant()
            }
        };

        await _repo.CreateCampAsync(camp, season, member, assignment, history);

        var persistedCamp = await _dbContext.Camps.AsNoTracking().FirstAsync(c => c.Id == camp.Id);
        persistedCamp.Slug.Should().Be("new-camp");
        (await _dbContext.CampSeasons.AsNoTracking().CountAsync(s => s.CampId == camp.Id)).Should().Be(1);
        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.CampSeasonId == season.Id)).Should().Be(1);
        (await _dbContext.CampRoleAssignments.AsNoTracking().CountAsync(a => a.CampSeasonId == season.Id)).Should().Be(1);
        (await _dbContext.CampHistoricalNames.AsNoTracking().CountAsync(h => h.CampId == camp.Id)).Should().Be(1);
    }

    [HumansFact]
    public async Task GetActiveLeadUserIdsAsync_ReturnsDistinctActiveLeadUsers()
    {
        // GetActiveLeadUserIdsAsync reads CampRoleAssignment where SpecialRole == Lead.
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var camp1 = await SeedCampAsync("camp-1");
        var camp2 = await SeedCampAsync("camp-2");

        var leadDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Lead);
        var workshopDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Workshop);
        var regularDef = await SeedRegularRoleDefinitionAsync();
        await SeedLeadAssignmentAsync(camp1.Id, leadDef.Id, userA);
        await SeedLeadAssignmentAsync(camp2.Id, leadDef.Id, userA); // same user, different camp
        await SeedLeadAssignmentAsync(camp2.Id, leadDef.Id, userB);
        // Negative — Workshop and regular role holders are NOT returned.
        await SeedLeadAssignmentAsync(camp1.Id, workshopDef.Id, Guid.NewGuid());
        await SeedLeadAssignmentAsync(camp1.Id, regularDef.Id, Guid.NewGuid());

        var result = await _repo.GetActiveLeadUserIdsAsync();

        result.Should().BeEquivalentTo([userA, userB]);
    }

    [HumansFact]
    public async Task SeasonExistsAsync_MatchesTheSeasonsEvent()
    {
        var camp = await SeedCampAsync("season-camp");
        var eventId = Guid.NewGuid();
        var season = BuildSeason(camp.Id, CampSeasonStatus.Pending, 2026);
        season.EventSettingsId = eventId;
        _dbContext.CampSeasons.Add(season);
        await _dbContext.SaveChangesAsync();

        (await _repo.SeasonExistsAsync(camp.Id, eventId)).Should().BeTrue();
        (await _repo.SeasonExistsAsync(camp.Id, Guid.NewGuid())).Should().BeFalse();
    }

    [HumansFact]
    public async Task EventScopedWrites_OtherEvents_AreIgnored()
    {
        var camp = await SeedCampAsync("unassigned");
        var current = BuildSeason(camp.Id, CampSeasonStatus.Active, 2026);
        var unassigned = BuildSeason(camp.Id, CampSeasonStatus.Active, 2026);
        var other = BuildSeason(camp.Id, CampSeasonStatus.Active, 2026);
        current.EventSettingsId = Guid.NewGuid();
        other.EventSettingsId = Guid.NewGuid();
        _dbContext.CampSeasons.AddRange(current, unassigned, other);
        await _dbContext.SaveChangesAsync();

        (await _repo.SeasonExistsAsync(camp.Id, Guid.NewGuid())).Should().BeFalse();
        (await _repo.SeasonExistsAsync(camp.Id, current.EventSettingsId.Value)).Should().BeTrue();
        var lockDate = new LocalDate(2026, 6, 1);
        (await _repo.SetNameLockDateForEventAsync(current.EventSettingsId.Value, lockDate)).Should().Be(1);
        await _dbContext.Entry(current).ReloadAsync();
        await _dbContext.Entry(unassigned).ReloadAsync();
        await _dbContext.Entry(other).ReloadAsync();
        current.NameLockDate.Should().Be(lockDate);
        unassigned.NameLockDate.Should().NotBe(lockDate);
        other.NameLockDate.Should().NotBe(lockDate);
    }

    [HumansFact]
    public async Task HasApprovedSeasonAsync_ActiveFullOrWithdrawn_IsTrue()
    {
        var camp = await SeedCampAsync("approved-camp");
        await SeedSeasonAsync(camp.Id, 2025, CampSeasonStatus.Withdrawn);
        await SeedSeasonAsync(camp.Id, 2026, CampSeasonStatus.Pending);

        (await _repo.HasApprovedSeasonAsync(camp.Id)).Should().BeTrue();
    }

    [HumansFact]
    public async Task HasApprovedSeasonAsync_ReturnsFalse_WhenAllPendingOrRejected()
    {
        var camp = await SeedCampAsync("never-approved");
        await SeedSeasonAsync(camp.Id, 2025, CampSeasonStatus.Rejected);
        await SeedSeasonAsync(camp.Id, 2026, CampSeasonStatus.Pending);

        (await _repo.HasApprovedSeasonAsync(camp.Id)).Should().BeFalse();
    }

    [HumansFact]
    public async Task CountImagesAsync_ReturnsCount()
    {
        var camp = await SeedCampAsync("image-camp");
        _dbContext.CampImages.Add(new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            FileName = "a",
            StoragePath = "a",
            ContentType = "image/jpeg",
            SortOrder = 0,
            UploadedAt = _clock.GetCurrentInstant()
        });
        _dbContext.CampImages.Add(new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = camp.Id,
            FileName = "b",
            StoragePath = "b",
            ContentType = "image/jpeg",
            SortOrder = 1,
            UploadedAt = _clock.GetCurrentInstant()
        });
        await _dbContext.SaveChangesAsync();

        (await _repo.CountImagesAsync(camp.Id)).Should().Be(2);
    }

    [HumansFact]
    public async Task GetSettingsReadOnlyAsync_ReturnsRow()
    {
        _dbContext.CampSettings.Add(new CampSettings
        {
            Id = Guid.NewGuid()
        });
        await _dbContext.SaveChangesAsync();

        var settings = await _repo.GetSettingsReadOnlyAsync();

        settings.Should().NotBeNull();
    }

    [HumansFact]
    public async Task SetRegistrationOpenAsync_InsertsThenReportsOnlyRealChanges()
    {
        var eventId = Guid.NewGuid();

        (await _repo.SetRegistrationOpenAsync(eventId, true)).Should().BeTrue();
        (await _repo.SetRegistrationOpenAsync(eventId, true)).Should().BeFalse();
        (await _repo.SetRegistrationOpenAsync(eventId, false)).Should().BeTrue();

        (await _repo.GetEventSettingsAsync()).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new CampEventSettings { EventSettingsId = eventId, RegistrationOpen = false });
    }

    [HumansFact]
    public async Task SaveFreeCampingAsync_ExistingEvent_PreservesRegistration()
    {
        var eventId = Guid.NewGuid();
        const string waterUrl = "https://example.com/water";
        const string mapUrl = "https://example.com/map";
        await _repo.SetRegistrationOpenAsync(eventId, true);
        await _repo.SetRegistrationInfoAsync(eventId, "Registration details");

        (await _repo.SaveFreeCampingAsync(eventId, waterUrl, mapUrl, "Guide")).Should().BeTrue();
        (await _repo.SaveFreeCampingAsync(eventId, waterUrl, mapUrl, "Guide")).Should().BeFalse();
        (await _repo.SaveFreeCampingAsync(eventId, null, mapUrl, "Guide")).Should().BeTrue();

        (await _repo.GetEventSettingsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new CampEventSettings
        {
            EventSettingsId = eventId,
            RegistrationOpen = true,
            RegistrationInfo = "Registration details",
            FreeCampingMapUrl = mapUrl,
            FreeCampingGuide = "Guide"
        });
    }

    [HumansFact]
    public async Task SaveFreeCampingAsync_MissingEvent_CreatesSettings()
    {
        var eventId = Guid.NewGuid();
        const string waterUrl = "https://example.com/water";

        (await _repo.SaveFreeCampingAsync(eventId, waterUrl, null, null)).Should().BeTrue();

        (await _repo.GetEventSettingsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new CampEventSettings
        {
            EventSettingsId = eventId,
            FreeWaterUrl = waterUrl
        });
    }

    [HumansFact]
    public async Task GetCampingPlansAsync_OptionalFilters_Intersect()
    {
        var eventId = Guid.NewGuid();
        var user = Guid.NewGuid();
        var match = new CampingPlan { EventSettingsId = eventId, UserId = user, Choice = CampingChoice.Free };
        _dbContext.CampingPlans.AddRange(
            match,
            new CampingPlan { EventSettingsId = Guid.NewGuid(), UserId = user, Choice = CampingChoice.Decline },
            new CampingPlan { EventSettingsId = eventId, UserId = Guid.NewGuid(), Choice = CampingChoice.Free });
        await _dbContext.SaveChangesAsync();

        (await _repo.GetCampingPlansAsync()).Should().HaveCount(3);
        (await _repo.GetCampingPlansAsync(eventId)).Should().HaveCount(2);
        (await _repo.GetCampingPlansAsync(userId: user)).Should().HaveCount(2);
        (await _repo.GetCampingPlansAsync(eventId, user)).Should().ContainSingle().Which.Id.Should().Be(match.Id);
    }

    [HumansFact]
    public async Task SaveCampingPlanAsync_ExistingEventUser_PreservesIdentity()
    {
        var season = await SeedCampWithSeasonAsync("updated-plan");
        var eventId = Guid.NewGuid();
        season.EventSettingsId = eventId;
        var user = Guid.NewGuid();
        var member = await SeedMemberAsync(season.Id, user, CampMemberStatus.Active);
        var plan = new CampingPlan
        {
            Id = Guid.NewGuid(),
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Free
        };
        var replacement = new CampingPlan
        {
            Id = Guid.NewGuid(),
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Named,
            Visibility = CampingVisibility.Group,
            CampMemberId = member.Id
        };

        (await _repo.SaveCampingPlanAsync(plan)).Should().BeTrue();
        (await _repo.SaveCampingPlanAsync(replacement)).Should().BeTrue();
        (await _repo.SaveCampingPlanAsync(replacement)).Should().BeFalse();

        (await _repo.GetCampingPlansAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new CampingPlan
        {
            Id = plan.Id,
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Named,
            Visibility = CampingVisibility.Group,
            CampMemberId = member.Id
        });
    }

    [HumansFact]
    public async Task SaveMemberAsync_Removal_ErasesLinkedPlan()
    {
        var season = await SeedCampWithSeasonAsync("removed-plan");
        var eventId = Guid.NewGuid();
        season.EventSettingsId = eventId;
        var user = Guid.NewGuid();
        var member = await SeedMemberAsync(season.Id, user, CampMemberStatus.Active);
        var otherEventPlan = new CampingPlan { EventSettingsId = Guid.NewGuid(), UserId = user, Choice = CampingChoice.Free };
        _dbContext.CampingPlans.AddRange(otherEventPlan, new CampingPlan
        {
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Named,
            CampMemberId = member.Id
        });
        await _dbContext.SaveChangesAsync();

        member.Status = CampMemberStatus.Removed;
        await _repo.SaveMemberAsync(member);

        (await _repo.GetCampingPlansAsync()).Should().ContainSingle().Which.Id.Should().Be(otherEventPlan.Id);
    }

    [HumansFact]
    public async Task SaveMemberAsync_PreviousMembershipRemoval_PreservesReplacementPlan()
    {
        var season = await SeedCampWithSeasonAsync("replacement-plan");
        var eventId = Guid.NewGuid();
        season.EventSettingsId = eventId;
        var user = Guid.NewGuid();
        var previousMember = await SeedMemberAsync(season.Id, user, CampMemberStatus.Removed);
        var currentMember = await SeedMemberAsync(season.Id, user, CampMemberStatus.Active);
        var plan = new CampingPlan
        {
            EventSettingsId = eventId,
            UserId = user,
            Choice = CampingChoice.Named,
            CampMemberId = currentMember.Id
        };
        _dbContext.CampingPlans.Add(plan);
        await _dbContext.SaveChangesAsync();

        await _repo.SaveMemberAsync(previousMember);

        (await _repo.GetCampingPlansAsync()).Should().ContainSingle().Which.CampMemberId.Should().Be(currentMember.Id);
    }

    [HumansFact]
    public async Task DeleteCampFootprintForUserAsync_FreeCamper_ErasesOwnPlans()
    {
        var user = Guid.NewGuid();
        var other = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        _dbContext.CampingPlans.AddRange(
            new CampingPlan { EventSettingsId = eventId, UserId = user, Choice = CampingChoice.Free },
            new CampingPlan { EventSettingsId = Guid.NewGuid(), UserId = user, Choice = CampingChoice.Decline },
            new CampingPlan { EventSettingsId = eventId, UserId = other, Choice = CampingChoice.Free });
        await _dbContext.SaveChangesAsync();

        await _repo.DeleteCampFootprintForUserAsync(user);

        (await _dbContext.CampingPlans.AsNoTracking().ToListAsync()).Should().ContainSingle()
            .Which.UserId.Should().Be(other);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_FreeCamper_ResetsSharingOnTransfer()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        _dbContext.CampingPlans.Add(new CampingPlan
        {
            EventSettingsId = Guid.NewGuid(),
            UserId = source,
            Choice = CampingChoice.Free,
            Visibility = CampingVisibility.Everyone
        });
        await _dbContext.SaveChangesAsync();

        await _repo.ReassignMembershipsToUserAsync(source, target);

        var plan = await _dbContext.CampingPlans.AsNoTracking().SingleAsync();
        plan.UserId.Should().Be(target);
        plan.Visibility.Should().Be(CampingVisibility.Private);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_BothAnswered_KeepsSurvivorChoice()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        _dbContext.CampingPlans.AddRange(
            new CampingPlan { EventSettingsId = eventId, UserId = source, Choice = CampingChoice.Free },
            new CampingPlan { EventSettingsId = eventId, UserId = target, Choice = CampingChoice.Decline });
        await _dbContext.SaveChangesAsync();

        await _repo.ReassignMembershipsToUserAsync(source, target);

        var plan = await _dbContext.CampingPlans.AsNoTracking().SingleAsync();
        plan.UserId.Should().Be(target);
        plan.Choice.Should().Be(CampingChoice.Decline);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_MergedMembers_PreservesConfirmationLink()
    {
        var season = await SeedCampWithSeasonAsync("camping-plan");
        var eventId = Guid.NewGuid();
        season.EventSettingsId = eventId;
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var original = await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);
        var survivor = await SeedMemberAsync(season.Id, target, CampMemberStatus.Pending);
        _dbContext.CampingPlans.Add(new CampingPlan
        {
            EventSettingsId = eventId,
            UserId = source,
            Choice = CampingChoice.Named,
            CampMemberId = original.Id,
            Visibility = CampingVisibility.Group
        });
        await _dbContext.SaveChangesAsync();

        await _repo.ReassignMembershipsToUserAsync(source, target);

        var plan = await _dbContext.CampingPlans.AsNoTracking().SingleAsync();
        plan.CampMemberId.Should().Be(survivor.Id);
        plan.UserId.Should().Be(target);
        plan.Visibility.Should().Be(CampingVisibility.Private);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_TargetNotMember_MovesMembership()
    {
        var season = await SeedCampWithSeasonAsync("merge-camp");
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);

        await _repo.ReassignMembershipsToUserAsync(source, target);

        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.UserId == source)).Should().Be(0);
        var moved = await _dbContext.CampMembers.AsNoTracking().SingleAsync(m => m.UserId == target);
        moved.CampSeasonId.Should().Be(season.Id);
        moved.Status.Should().Be(CampMemberStatus.Active);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_CarriesRoleAssignments_WhenMembershipMoves()
    {
        var season = await SeedCampWithSeasonAsync("role-camp");
        var leadDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Lead);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var member = await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);
        await SeedAssignmentAsync(season.Id, leadDef.Id, member.Id);

        await _repo.ReassignMembershipsToUserAsync(source, target);

        var assignment = await _dbContext.CampRoleAssignments.AsNoTracking()
            .Include(a => a.CampMember)
            .SingleAsync(a => a.CampSeasonId == season.Id);
        assignment.CampMember.UserId.Should().Be(target);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ReassignMembershipsToUserAsync_Folding_CommitsTogether(bool failMemberRemoval)
    {
        var season = await SeedCampWithSeasonAsync("collide-camp");
        var leadDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Lead);
        var workshopDef = await SeedSpecialRoleDefinitionAsync(CampSpecialRole.Workshop);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var sourceMember = await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);
        var targetMember = await SeedMemberAsync(season.Id, target, CampMemberStatus.Active);
        // Shared role (lead) must dedup to one; source-only role (workshop) must move across.
        await SeedAssignmentAsync(season.Id, leadDef.Id, sourceMember.Id);
        await SeedAssignmentAsync(season.Id, leadDef.Id, targetMember.Id);
        await SeedAssignmentAsync(season.Id, workshopDef.Id, sourceMember.Id);

        var probe = new MergeTransactionProbe(failMemberRemoval);
        var options = new DbContextOptionsBuilder<CampsDbContext>(
                (DbContextOptions<CampsDbContext>)_dbContext.GetService<IDbContextOptions>())
            .AddInterceptors(probe).Options;
        var repo = new CampRepository(new TestDbContextFactory<CampsDbContext>(options));
        if (failMemberRemoval)
        {
            Func<Task> merge = () => repo.ReassignMembershipsToUserAsync(source, target);
            await merge.Should().ThrowAsync<IOException>();
        }
        else
        {
            await repo.ReassignMembershipsToUserAsync(source, target);
        }

        probe.TransactionIds.Should().HaveCount(2).And.NotContainNulls();
        probe.TransactionIds.Distinct(StringComparer.Ordinal).Should().ContainSingle();
        probe.CompletedStatus.Should().Be(failMemberRemoval ? TransactionStatus.Aborted : TransactionStatus.Committed);
        Transaction.Current.Should().BeNull();
        if (failMemberRemoval) return;

        // Source's duplicate membership is gone; survivor keeps exactly one for the season.
        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.UserId == source)).Should().Be(0);
        (await _dbContext.CampMembers.AsNoTracking()
            .CountAsync(m => m.UserId == target && m.CampSeasonId == season.Id)).Should().Be(1);
        // Survivor's member now holds both roles, lead deduped.
        var targetAssignments = await _dbContext.CampRoleAssignments.AsNoTracking()
            .Where(a => a.CampMemberId == targetMember.Id).ToListAsync();
        targetAssignments.Select(a => a.CampRoleDefinitionId)
            .Should().BeEquivalentTo(new[] { leadDef.Id, workshopDef.Id });
        // Nothing left dangling on the deleted source member.
        (await _dbContext.CampRoleAssignments.AsNoTracking()
            .CountAsync(a => a.CampMemberId == sourceMember.Id)).Should().Be(0);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_RemovedSource_IsRepointed()
    {
        var season = await SeedCampWithSeasonAsync("history-camp");
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SeedMemberAsync(season.Id, source, CampMemberStatus.Removed);
        await SeedMemberAsync(season.Id, target, CampMemberStatus.Active);

        await _repo.ReassignMembershipsToUserAsync(source, target);

        // Removed rows ignore the active-unique index, so the history row carries over
        // and coexists with the survivor's live membership.
        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.UserId == source)).Should().Be(0);
        var targetMembers = await _dbContext.CampMembers.AsNoTracking()
            .Where(m => m.UserId == target && m.CampSeasonId == season.Id).ToListAsync();
        targetMembers.Select(m => m.Status)
            .Should().BeEquivalentTo(new[] { CampMemberStatus.Active, CampMemberStatus.Removed });
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_IsIdempotent_WhenRunTwice()
    {
        var season = await SeedCampWithSeasonAsync("idem-camp");
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);

        using var scope = new TransactionScope(TransactionScopeOption.Required,
            new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted },
            TransactionScopeAsyncFlowOption.Enabled);
        await _repo.ReassignMembershipsToUserAsync(source, target);
        // Second run finds nothing left on source — must be a safe no-op, not a duplicate or throw.
        await _repo.ReassignMembershipsToUserAsync(source, target);

        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.UserId == source)).Should().Be(0);
        (await _dbContext.CampMembers.AsNoTracking()
            .CountAsync(m => m.UserId == target && m.CampSeasonId == season.Id)).Should().Be(1);
        Transaction.Current!.TransactionInformation.Status.Should().Be(TransactionStatus.Active);
        scope.Complete();
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_ActiveIntoPending_KeepsActive()
    {
        var season = await SeedCampWithSeasonAsync("status-camp");
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);
        await SeedMemberAsync(season.Id, target, CampMemberStatus.Pending);

        await _repo.ReassignMembershipsToUserAsync(source, target);

        // Survivor must not be downgraded to the target's Pending state — active
        // role-assignment queries filter Status == Active, so a Pending survivor
        // would silently lose the leads the archived account held.
        var survivor = await _dbContext.CampMembers.AsNoTracking()
            .SingleAsync(m => m.UserId == target && m.CampSeasonId == season.Id);
        survivor.Status.Should().Be(CampMemberStatus.Active);
        (await _dbContext.CampMembers.AsNoTracking().CountAsync(m => m.UserId == source)).Should().Be(0);
    }

    [HumansFact]
    public async Task ReassignMembershipsToUserAsync_CollidingMember_KeepsEarlyEntry()
    {
        var season = await SeedCampWithSeasonAsync("ee-fold-camp");
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var sourceMember = await SeedMemberAsync(season.Id, source, CampMemberStatus.Active);
        sourceMember.HasEarlyEntry = true;
        await _dbContext.SaveChangesAsync();
        await SeedMemberAsync(season.Id, target, CampMemberStatus.Active); // survivor has no EE grant

        await _repo.ReassignMembershipsToUserAsync(source, target);

        // The archived member's early-entry grant must survive the collision-drop.
        var survivor = await _dbContext.CampMembers.AsNoTracking()
            .SingleAsync(m => m.UserId == target && m.CampSeasonId == season.Id);
        survivor.HasEarlyEntry.Should().BeTrue();
    }

    private async Task<CampSeason> SeedCampWithSeasonAsync(string slug)
    {
        var camp = await SeedCampAsync(slug);
        var season = BuildSeason(camp.Id, CampSeasonStatus.Active, 2026);
        _dbContext.CampSeasons.Add(season);
        await _dbContext.SaveChangesAsync();
        return season;
    }

    private async Task<CampMember> SeedMemberAsync(Guid seasonId, Guid userId, CampMemberStatus status)
    {
        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = seasonId,
            UserId = userId,
            Status = status,
            RequestedAt = _clock.GetCurrentInstant(),
            ConfirmedAt = status == CampMemberStatus.Active ? _clock.GetCurrentInstant() : null,
        };
        _dbContext.CampMembers.Add(member);
        await _dbContext.SaveChangesAsync();
        return member;
    }

    private async Task SeedAssignmentAsync(Guid seasonId, Guid roleDefinitionId, Guid campMemberId)
    {
        _dbContext.CampRoleAssignments.Add(new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampSeasonId = seasonId,
            CampRoleDefinitionId = roleDefinitionId,
            CampMemberId = campMemberId,
            AssignedAt = _clock.GetCurrentInstant(),
            AssignedByUserId = Guid.NewGuid(),
        });
        await _dbContext.SaveChangesAsync();
    }

    private async Task<Camp> SeedCampAsync(string slug)
    {
        var camp = BuildCamp(slug);
        _dbContext.Camps.Add(camp);
        await _dbContext.SaveChangesAsync();
        return camp;
    }

    private async Task SeedSeasonAsync(Guid campId, int year, CampSeasonStatus status)
    {
        _dbContext.CampSeasons.Add(BuildSeason(campId, status, year));
        await _dbContext.SaveChangesAsync();
    }

    private Camp BuildCamp(string slug) => new()
    {
        Id = Guid.NewGuid(),
        Slug = slug,
        ContactEmail = $"{slug}@example.com",
        ContactPhone = "+34600000000",
        CreatedByUserId = Guid.NewGuid(),
        CreatedAt = _clock.GetCurrentInstant(),
        UpdatedAt = _clock.GetCurrentInstant()
    };

    private CampSeason BuildSeason(Guid campId, CampSeasonStatus status, int year) => new()
    {
        Id = Guid.NewGuid(),
        CampId = campId,
        Year = year,
        Name = $"Season-{year}",
        Status = status,
        BlurbLong = "long",
        BlurbShort = "short",
        Languages = "EN",
        AcceptingMembers = YesNoMaybe.Yes,
        KidsWelcome = YesNoMaybe.No,
        KidsVisiting = KidsVisitingPolicy.DaytimeOnly,
        HasPerformanceSpace = PerformanceSpaceStatus.No,
        Vibes = [],
        AdultPlayspace = AdultPlayspacePolicy.No,
        MemberCount = 10,
        CreatedAt = _clock.GetCurrentInstant(),
        UpdatedAt = _clock.GetCurrentInstant()
    };

    private async Task<CampRoleDefinition> SeedSpecialRoleDefinitionAsync(CampSpecialRole specialRole)
    {
        var slug = specialRole.ToString().ToLowerInvariant() + "-test";
        var def = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            Name = $"{specialRole} Test Definition",
            Slug = slug,
            SlotCount = 5,
            MinimumRequired = 0,
            SortOrder = 0,
            SpecialRole = specialRole,
            CreatedAt = _clock.GetCurrentInstant(),
            UpdatedAt = _clock.GetCurrentInstant(),
        };
        _dbContext.CampRoleDefinitions.Add(def);
        await _dbContext.SaveChangesAsync();
        return def;
    }

    private async Task<CampRoleDefinition> SeedRegularRoleDefinitionAsync()
    {
        var def = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            Name = $"Regular Role {Guid.NewGuid():N}".Substring(0, 30),
            Slug = $"regular-{Guid.NewGuid():N}".Substring(0, 20),
            SlotCount = 1,
            MinimumRequired = 0,
            SortOrder = 100,
            SpecialRole = CampSpecialRole.None,
            CreatedAt = _clock.GetCurrentInstant(),
            UpdatedAt = _clock.GetCurrentInstant(),
        };
        _dbContext.CampRoleDefinitions.Add(def);
        await _dbContext.SaveChangesAsync();
        return def;
    }

    private async Task SeedLeadAssignmentAsync(Guid campId, Guid roleDefinitionId, Guid userId)
    {
        // Lands the assignment via the camp's current season and an Active CampMember.
        var season = await _dbContext.CampSeasons.FirstOrDefaultAsync(s => s.CampId == campId);
        if (season is null)
        {
            season = BuildSeason(campId, CampSeasonStatus.Active, year: 2026);
            _dbContext.CampSeasons.Add(season);
            await _dbContext.SaveChangesAsync();
        }

        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = userId,
            Status = CampMemberStatus.Active,
            RequestedAt = _clock.GetCurrentInstant(),
            ConfirmedAt = _clock.GetCurrentInstant(),
        };
        _dbContext.CampMembers.Add(member);

        var assignment = new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            CampRoleDefinitionId = roleDefinitionId,
            CampMemberId = member.Id,
            AssignedAt = _clock.GetCurrentInstant(),
            AssignedByUserId = userId,
        };
        _dbContext.CampRoleAssignments.Add(assignment);
        await _dbContext.SaveChangesAsync();
    }
}
