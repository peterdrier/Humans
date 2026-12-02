using Humans.Consent.Contracts;
using System.Diagnostics.Metrics;
using System.Reflection;
using Humans.Governance.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime.Testing;
using Humans.Users.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NodaTime;
using MemberApplication = Humans.Governance.Domain.Application;
using Humans.Governance.Data;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Governance.Tests.Data;

public sealed class ApplicationRepositoryTests : IDisposable
{
    private readonly GovernanceDbContext _dbContext;
    private readonly ApplicationRepository _repo;
    private readonly DbContextOptions<GovernanceDbContext> _options;

    public ApplicationRepositoryTests()
    {
        var options = TestDbOptions.InMemory<GovernanceDbContext>();
        _options = options;
        _dbContext = new GovernanceDbContext(options);
        _repo = new ApplicationRepository(new TestDbContextFactory<GovernanceDbContext>(options));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RenewalCandidates_DoNotFallBackToAnOlderApproval(bool latestAlreadyReminded)
    {
        var today = new LocalDate(2027, 11, 1);
        var userId = Guid.NewGuid();
        var older = SeedApp(userId, Instant.FromUtc(2025, 10, 1, 0, 0));
        var latest = SeedApp(userId, Instant.FromUtc(2027, 10, 1, 0, 0));
        var otherTier = SeedApp(userId, tier: MembershipTier.Asociado);
        var otherUser = SeedApp();
        foreach (var application in new[] { older, latest, otherTier, otherUser })
        {
            application.Approve(Guid.NewGuid(), null, new FakeClock(Instant.FromUtc(2027, 10, 31, 0, 0)));
            application.TermExpiresAt = new LocalDate(2027, 12, 31);
        }
        if (latestAlreadyReminded)
            latest.RenewalReminderSentAt = Instant.FromUtc(2027, 10, 31, 0, 0);
        else
            latest.TermExpiresAt = new LocalDate(2029, 12, 31);
        await _dbContext.SaveChangesAsync();

        var candidates = await _repo.GetExpiringApplicationsNeedingReminderAsync(
            today, today.PlusDays(90));

        candidates.Select(a => a.Id).Should().BeEquivalentTo([otherTier.Id, otherUser.Id]);
    }

    [HumansFact]
    public async Task GetFilteredAsync_LargePageDoesNotWrapToEarlierApplications()
    {
        SeedApp();
        var first = await _repo.GetFilteredAsync(null, null, null, 1, 50);
        first.Items.Should().ContainSingle();
        var result = await _repo.GetFilteredAsync(null, null, null, int.MaxValue, 50);
        result.Items.Should().BeEmpty();
        result.TotalCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetByIdAsync_IncludesAggregateLocalNavs()
    {
        var app = SeedApp();
        _dbContext.BoardVotes.Add(new BoardVote
        {
            Id = Guid.NewGuid(),
            ApplicationId = app.Id,
            BoardMemberUserId = Guid.NewGuid(),
            Vote = VoteChoice.Yay,
            VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0)
        });
        await _dbContext.SaveChangesAsync();

        var result = await _repo.GetByIdAsync(app.Id);

        result.Should().NotBeNull();
        result.BoardVotes.Should().HaveCount(1);
        result.StateHistory.Should().NotBeNull();
    }

    [HumansFact]
    public async Task GetByIdAsync_NonExistent_ReturnsNull()
    {
        var result = await _repo.GetByIdAsync(Guid.NewGuid());
        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetByUserIdAsync_ReturnsAllApplicationsForUser()
    {
        // Display ordering (SubmittedAt desc) lives in the controller; the repository only
        // scopes by user.
        var userId = Guid.NewGuid();
        var older = SeedApp(userId, submittedAt: Instant.FromUtc(2026, 1, 1, 0, 0));
        var newer = SeedApp(userId, submittedAt: Instant.FromUtc(2026, 3, 1, 0, 0));

        var result = await _repo.GetByUserIdAsync(userId);

        result.Should().HaveCount(2);
        result.Select(a => a.Id).Should().BeEquivalentTo([older.Id, newer.Id]);
    }

    [HumansFact]
    public async Task GetByUserIdAsync_ExcludesOtherUsers()
    {
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        SeedApp(userA);
        SeedApp(userB);

        var result = await _repo.GetByUserIdAsync(userA);

        result.Should().HaveCount(1);
        result[0].UserId.Should().Be(userA);
    }

    [HumansFact]
    public async Task AnySubmittedForUserAsync_MatchesOnlyTheApplicantsOwnRow()
    {
        var userId = Guid.NewGuid();
        SeedApp(userId);

        (await _repo.AnySubmittedForUserAsync(userId)).Should().BeTrue();
        (await _repo.AnySubmittedForUserAsync(Guid.NewGuid())).Should().BeFalse();
    }

    [HumansFact]
    public async Task AnySubmittedForUserAsync_DoesNotMatchAnApprovedApplication()
    {
        var userId = Guid.NewGuid();
        var approved = SeedApp(userId);
        approved.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        await _dbContext.SaveChangesAsync();

        (await _repo.AnySubmittedForUserAsync(userId)).Should().BeFalse();
    }

    [HumansFact]
    public async Task CountByStatusAsync_CountsOnlyMatchingStatus()
    {
        SeedApp();
        SeedApp();

        (await _repo.CountByStatusAsync(ApplicationStatus.Submitted)).Should().Be(2);
        (await _repo.CountByStatusAsync(ApplicationStatus.Approved)).Should().Be(0);
    }

    [HumansFact]
    public async Task GetFilteredAsync_DefaultsToSubmitted()
    {
        var submitted = SeedApp();
        var approved = SeedApp();
        approved.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        await _dbContext.SaveChangesAsync();

        var (items, total) = await _repo.GetFilteredAsync(status: null, tier: null, userId: null, page: 1, pageSize: 10);

        total.Should().Be(1);
        items.Should().HaveCount(1);
        items[0].Id.Should().Be(submitted.Id);
    }

    [HumansFact]
    public async Task GetFilteredAsync_FiltersByStatus()
    {
        SeedApp();
        var approved = SeedApp();
        approved.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        await _dbContext.SaveChangesAsync();

        var (items, total) = await _repo.GetFilteredAsync(ApplicationStatus.Approved, null, null, 1, 10);

        total.Should().Be(1);
        items[0].Id.Should().Be(approved.Id);
    }

    [HumansFact]
    public async Task GetFilteredAsync_FiltersByTier()
    {
        SeedApp(tier: MembershipTier.Colaborador);
        SeedApp(tier: MembershipTier.Asociado);

        var (items, total) = await _repo.GetFilteredAsync(
            ApplicationStatus.Submitted, MembershipTier.Asociado, null, 1, 10);

        total.Should().Be(1);
        items[0].MembershipTier.Should().Be(MembershipTier.Asociado);
    }

    [HumansFact]
    public async Task GetFilteredAsync_OnePersonShowsEveryStatus()
    {
        var submitted = SeedApp();
        var approved = SeedApp(userId: submitted.UserId);
        approved.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        SeedApp();
        await _dbContext.SaveChangesAsync();

        var (items, total) = await _repo.GetFilteredAsync(
            null, null, submitted.UserId, 1, 10);

        total.Should().Be(2);
        items.Select(a => a.Id).Should().BeEquivalentTo([submitted.Id, approved.Id]);
    }

    [HumansFact]
    public async Task GetFilteredAsync_Pagination()
    {
        for (var i = 0; i < 3; i++)
            SeedApp();

        var (items, total) = await _repo.GetFilteredAsync(
            ApplicationStatus.Submitted, null, null, page: 1, pageSize: 2);

        total.Should().Be(3);
        items.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task AddAsync_PersistsApplication()
    {
        var app = new MemberApplication
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            MembershipTier = MembershipTier.Colaborador,
            Motivation = "m",
            SubmittedAt = Instant.FromUtc(2026, 3, 1, 12, 0),
            UpdatedAt = Instant.FromUtc(2026, 3, 1, 12, 0)
        };

        await _repo.AddAsync(app);

        var reloaded = await _dbContext.Applications.FindAsync(app.Id);
        reloaded.Should().NotBeNull();
    }

    [HumansFact]
    public async Task FinalizeAsync_DeletesAllBoardVotesForApplication()
    {
        var app = SeedApp();
        await _dbContext.BoardVotes.AddRangeAsync(
            new BoardVote { Id = Guid.NewGuid(), ApplicationId = app.Id, BoardMemberUserId = Guid.NewGuid(), Vote = VoteChoice.Yay, VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0) },
            new BoardVote { Id = Guid.NewGuid(), ApplicationId = app.Id, BoardMemberUserId = Guid.NewGuid(), Vote = VoteChoice.No, VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0) });
        await _dbContext.SaveChangesAsync();

        app.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        await _repo.FinalizeAsync(app);

        var remaining = await _dbContext.BoardVotes.Where(bv => bv.ApplicationId == app.Id).ToListAsync();
        remaining.Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ApplicationMutation_PreservesExistingChildren(bool finalize)
    {
        var app = SeedApp();
        app.StateHistory.Add(new ApplicationStateHistory
        {
            ApplicationId = app.Id,
            Status = ApplicationStatus.Submitted,
            ChangedByUserId = app.UserId,
            ChangedAt = app.SubmittedAt,
            Notes = "Original submission"
        });
        app.BoardVotes.Add(new BoardVote
        {
            ApplicationId = app.Id,
            BoardMemberUserId = Guid.NewGuid(),
            Vote = VoteChoice.Yay,
            VotedAt = app.SubmittedAt
        });
        await _dbContext.SaveChangesAsync();

        var recorder = new ChildWriteRecorder();
        var options = new DbContextOptionsBuilder<GovernanceDbContext>(_options)
            .AddInterceptors(recorder).Options;
        var repo = new ApplicationRepository(new TestDbContextFactory<GovernanceDbContext>(options));
        var detached = (await repo.GetByIdAsync(app.Id))!;
        var clock = new FakeClock(app.SubmittedAt + Duration.FromHours(1));
        if (finalize)
        {
            detached.Approve(Guid.NewGuid(), "Approved", clock);
            await repo.FinalizeAsync(detached);
        }
        else
        {
            detached.Withdraw(clock);
            await repo.UpdateAsync(detached);
        }

        var stored = (await repo.GetByIdAsync(app.Id))!;
        stored.Status.Should().Be(finalize ? ApplicationStatus.Approved : ApplicationStatus.Withdrawn);
        stored.StateHistory.Should().ContainSingle(h => h.Notes == "Original submission");
        stored.BoardVotes.Should().HaveCount(finalize ? 0 : 1);
        recorder.ModifiedChildren.Should().Be(0);
    }

    [HumansFact]
    public async Task FinalizeAsync_DoesNotDeleteVotesOnOtherApplications()
    {
        var appA = SeedApp();
        var appB = SeedApp();
        _dbContext.BoardVotes.Add(new BoardVote { Id = Guid.NewGuid(), ApplicationId = appB.Id, BoardMemberUserId = Guid.NewGuid(), Vote = VoteChoice.Yay, VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0) });
        await _dbContext.SaveChangesAsync();

        appA.Approve(Guid.NewGuid(), "ok", new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));
        await _repo.FinalizeAsync(appA);

        var otherVotes = await _dbContext.BoardVotes.Where(bv => bv.ApplicationId == appB.Id).ToListAsync();
        otherVotes.Should().HaveCount(1);
    }

    [HumansFact]
    public async Task GetVoterIdsForApplicationAsync_ReturnsEveryVoterOnce()
    {
        var app = SeedApp();
        var voter1 = Guid.NewGuid();
        var voter2 = Guid.NewGuid();
        await _dbContext.BoardVotes.AddRangeAsync(
            new BoardVote { Id = Guid.NewGuid(), ApplicationId = app.Id, BoardMemberUserId = voter1, Vote = VoteChoice.Yay, VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0) },
            new BoardVote { Id = Guid.NewGuid(), ApplicationId = app.Id, BoardMemberUserId = voter2, Vote = VoteChoice.No, VotedAt = Instant.FromUtc(2026, 3, 1, 12, 0) });
        await _dbContext.SaveChangesAsync();

        var ids = await _repo.GetVoterIdsForApplicationAsync(app.Id);

        ids.Should().BeEquivalentTo([voter1, voter2]);
    }

    [HumansFact]
    public async Task GetVoterIdsForApplicationAsync_EmptyForNoVotes()
    {
        var app = SeedApp();

        var ids = await _repo.GetVoterIdsForApplicationAsync(app.Id);

        ids.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateAsync_PersistsMutations()
    {
        var app = SeedApp();
        app.Withdraw(new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0)));

        await _repo.UpdateAsync(app);

        var reloaded = await _dbContext.Applications.FindAsync(app.Id);
        reloaded!.Status.Should().Be(ApplicationStatus.Withdrawn);
    }

    [HumansFact]
    public async Task ScrubFreeTextForUserAsync_removes_the_erased_persons_prose_and_keeps_governance_records()
    {
        var erasedUserId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var scrubbedAt = Instant.FromUtc(2026, 9, 21, 6, 0);
        var clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        var ownApplication = SeedApp(erasedUserId);
        ownApplication.AdditionalInfo = "private context";
        ownApplication.SignificantContribution = "private contribution";
        ownApplication.RoleUnderstanding = "private understanding";
        ownApplication.DecisionNote = "private decision";
        ownApplication.StateHistory.Add(new ApplicationStateHistory
        {
            ApplicationId = ownApplication.Id,
            Status = ApplicationStatus.Submitted,
            ChangedByUserId = erasedUserId,
            ChangedAt = clock.GetCurrentInstant(),
            Notes = "private state note"
        });

        var reviewedApplication = SeedApp(otherUserId);
        reviewedApplication.DecisionNote = "private reviewer decision";
        reviewedApplication.Approve(erasedUserId, "private reviewer note", clock);
        await _dbContext.BoardVotes.AddAsync(new BoardVote
        {
            Id = Guid.NewGuid(),
            ApplicationId = reviewedApplication.Id,
            BoardMemberUserId = erasedUserId,
            Vote = VoteChoice.Yay,
            Note = "private vote note",
            VotedAt = clock.GetCurrentInstant()
        });
        await _dbContext.SaveChangesAsync();

        await _repo.ScrubFreeTextForUserAsync(erasedUserId, scrubbedAt);

        _dbContext.ChangeTracker.Clear();
        var own = await _dbContext.Applications.Include(application => application.StateHistory)
            .SingleAsync(application => application.Id == ownApplication.Id);
        own.Motivation.Should().BeEmpty();
        own.AdditionalInfo.Should().BeNull();
        own.SignificantContribution.Should().BeNull();
        own.RoleUnderstanding.Should().BeNull();
        own.DecisionNote.Should().BeNull();
        own.UpdatedAt.Should().Be(scrubbedAt);
        own.UserId.Should().Be(erasedUserId);
        own.StateHistory.Should().AllSatisfy(history => history.Notes.Should().BeNull());

        var reviewed = await _dbContext.Applications.Include(application => application.StateHistory)
            .SingleAsync(application => application.Id == reviewedApplication.Id);
        reviewed.UserId.Should().Be(otherUserId);
        reviewed.Motivation.Should().Be("m");
        reviewed.DecisionNote.Should().BeNull();
        reviewed.StateHistory.Should().AllSatisfy(history => history.Notes.Should().BeNull());

        var vote = await _dbContext.BoardVotes.SingleAsync(item => item.ApplicationId == reviewedApplication.Id);
        vote.Note.Should().BeNull();
        vote.UpdatedAt.Should().Be(scrubbedAt);
    }

    [HumansFact]
    public async Task AsociadosGauge_CountsDistinctActiveAsociadoTermsInsteadOfAllApprovals()
    {
        var clock = new FakeClock(Instant.FromUtc(2026, 10, 17, 12, 0));
        var today = clock.GetCurrentInstant().InUtc().Date;
        var activeUser = Guid.NewGuid();
        var active = SeedApp(activeUser, tier: MembershipTier.Asociado);
        var renewal = SeedApp(activeUser, tier: MembershipTier.Asociado);
        var expiresToday = SeedApp(tier: MembershipTier.Asociado);
        var expired = SeedApp(tier: MembershipTier.Asociado);
        var colaborador = SeedApp();
        foreach (var app in new[] { active, renewal, expiresToday, expired, colaborador })
            app.Approve(Guid.NewGuid(), null, clock);
        expiresToday.TermExpiresAt = today;
        expired.TermExpiresAt = today.PlusDays(-1);
        SeedApp(tier: MembershipTier.Asociado); // A submitted application is not a term.
        await _dbContext.SaveChangesAsync();

        var applications = Substitute.For<IGovernanceManagement>();
        var tierReads = Substitute.For<IGovernanceService>();
        tierReads.GetActiveApprovedTierUserIdsAsync(
                Arg.Any<MembershipTier>(), Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(call => _repo.GetActiveApprovedTierUserIdsAsync(
                call.Arg<MembershipTier>(), call.Arg<LocalDate>(), call.Arg<CancellationToken>()));
        var users = Substitute.For<IUserService>();
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UserInfo>)[]);
        var membership = Substitute.For<IConsentService>();
        membership.GetConsentedUsersForTeamAsync(
                Arg.Any<IEnumerable<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<Guid>());
        membership.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>(), Arg.Any<CancellationToken>())
            .Returns([]);
        var services = new ServiceCollection();
        services.AddSingleton(applications);
        services.AddSingleton(tierReads);
        services.AddSingleton(users);
        services.AddSingleton(membership);
        services.AddSingleton<IClock>(clock);
        using var provider = services.BuildServiceProvider();
        using var sut = new GovernanceMetricsService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<GovernanceMetricsService>.Instance);
        var refresh = typeof(GovernanceMetricsService).GetMethod(
            "RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)refresh.Invoke(sut, null)!;

        int? observed = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (string.Equals(instrument.Meter.Name, "Humans.Metrics", StringComparison.Ordinal)
                && string.Equals(instrument.Name, "humans.asociados", StringComparison.Ordinal))
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => observed = value);
        listener.Start();
        listener.RecordObservableInstruments();

        observed.Should().Be(2);
    }

    private sealed class ChildWriteRecorder : SaveChangesInterceptor
    {
        public int ModifiedChildren { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ModifiedChildren += eventData.Context!.ChangeTracker.Entries().Count(e =>
                e.State == EntityState.Modified && e.Entity is ApplicationStateHistory or BoardVote);
            return ValueTask.FromResult(result);
        }
    }

    private MemberApplication SeedApp(
        Guid? userId = null,
        Instant? submittedAt = null,
        MembershipTier tier = MembershipTier.Colaborador)
    {
        var app = new MemberApplication
        {
            Id = Guid.NewGuid(),
            UserId = userId ?? Guid.NewGuid(),
            MembershipTier = tier,
            Motivation = "m",
            SubmittedAt = submittedAt ?? Instant.FromUtc(2026, 3, 1, 12, 0),
            UpdatedAt = submittedAt ?? Instant.FromUtc(2026, 3, 1, 12, 0)
        };
        _dbContext.Applications.Add(app);
        _dbContext.SaveChanges();
        return app;
    }
}
