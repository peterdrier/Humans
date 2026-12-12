using System.Security.Claims;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Budget.Contracts;
using Humans.Campaigns.Contracts;
using Humans.Governance.Contracts;
using Humans.Teams.Contracts;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Controllers;
using Humans.Tickets.Data;
using Humans.Tickets.Services;
using Humans.Tickets.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;
using TicketRow = Humans.Tickets.Domain.EventParticipation;

namespace Humans.Tickets.Tests.Services;

public sealed class EventParticipationServiceTests : IDisposable
{
    private FakeCurrentUserContext Caller { get; } = new();

    private static readonly Instant Now = Instant.FromUtc(2026, 10, 21, 12, 0);
    private static readonly Instant Earlier = Instant.FromUtc(2026, 7, 8, 9, 0);

    private readonly FakeClock _clock = new(Now);
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly TicketsDbContext _db;
    private readonly EventParticipationService _sut;
    private readonly TicketQueryService _queries;

    public EventParticipationServiceTests()
    {
        var options = TestDbOptions.InMemory<TicketsDbContext>();
        _db = new TicketsDbContext(options);
        var repo = new EventParticipationRepository(new TestDbContextFactory<TicketsDbContext>(options));
        IReadOnlyList<EventSettingsInfo> events =
            [.. Enumerable.Range(2023, 5).Select(y => BurnFixtures.Burn(id: E(y), eventName: $"Burn {y}", year: y))];
        _settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns(events);
        _queries = new TicketQueryService(FixedOrgTimeZone.Madrid, Substitute.For<ITicketRepository>(),
            Substitute.For<ITicketTransferRepository>(), Substitute.For<IBudgetService>(),
            Substitute.For<ICampaignService>(), _users, Substitute.For<IUserEmailService>(),
            Substitute.For<ITeamService>(), Substitute.For<IGovernanceService>(),
            _settings, _audit, _clock, repo,
            Substitute.For<Humans.Tickets.Services.Checkout.ITicketCheckoutService>(), TestTicketsCaller.Create(Caller));
        _sut = new EventParticipationService(repo, _queries, _settings, _audit, _clock,
            NullLogger<EventParticipationService>.Instance);
    }

    public void Dispose() => _db.Dispose();

    /// <summary>The event of a year. Seeded rows carry only their year, as rows from before event ids do.</summary>
    private static Guid E(int year) => new(year, 0, 0, new byte[8]);

    private UserInfo SeedUser(params (int Year, ParticipationStatus Status, ParticipationSource Source)[] rows)
    {
        var userId = Guid.NewGuid();
        var info = UserInfo.Create(
            new User { Id = userId, BurnerName = "Ana", CreatedAt = Now }, [], [], null);
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(info);
        _db.EventParticipations.AddRange(rows.Select(r => new TicketRow
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Year = r.Year,
            Status = r.Status,
            Source = r.Source,
            DeclaredAt = r.Status == ParticipationStatus.NotAttending ? Earlier : null,
            CheckedInAt = r.Status == ParticipationStatus.Attended ? Earlier : null,
        }));
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return info;
    }

    private Task<List<TicketRow>> RowsAsync(Guid userId) =>
        _db.EventParticipations.AsNoTracking().Where(r => r.UserId == userId).ToListAsync();

    [HumansFact]
    public async Task Read_LegacyRows_ReadAsTheirYearsEvent()
    {
        var user = SeedUser(
            (2025, ParticipationStatus.Attended, ParticipationSource.TicketSync),
            (2026, ParticipationStatus.Ticketed, ParticipationSource.TicketSync));

        (await _queries.GetParticipationsAsync(user.Id)).Should().BeEquivalentTo(
        [
            new { EventSettingsId = (Guid?)E(2025), Status = ParticipationStatus.Attended, OnsiteSince = (Instant?)Earlier },
            new { EventSettingsId = (Guid?)E(2026), Status = ParticipationStatus.Ticketed, OnsiteSince = (Instant?)null },
        ], o => o.ExcludingMissingMembers());

        await _sut.RecordParticipationAsync(user.Id, E(2026), ParticipationStatus.Attended, Now);

        var read = await _queries.GetParticipationsAsync(user.Id);
        read.Single(p => p.EventSettingsId == E(2026)).OnsiteSince.Should().Be(Now);
        read.Single(p => p.EventSettingsId == E(2025)).Status.Should().Be(ParticipationStatus.Attended);
        (await _queries.GetAllParticipationsAsync()).Should().BeEquivalentTo(read);
    }

    [HumansFact]
    public async Task Read_AMergedAwayId_ResolvesToTheSurvivorsParticipations()
    {
        var survivor = SeedUser((2026, ParticipationStatus.Ticketed, ParticipationSource.TicketSync));
        var archivedId = Guid.NewGuid();
        _users.GetUserInfoAsync(archivedId, Arg.Any<CancellationToken>()).Returns(survivor);

        (await _queries.GetParticipationsAsync(archivedId)).Should().ContainSingle()
            .Which.UserId.Should().Be(survivor.Id);
    }

    [HumansFact]
    public async Task Undo_OfAnExistingDeclaration_DeletesTheRow()
    {
        var user = SeedUser((2026, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared));

        (await _sut.UndoNotAttendingAsync(user.Id, E(2026))).Should().BeTrue();

        (await _queries.GetParticipationsAsync(user.Id)).Should().BeEmpty();
        (await _queries.GetAllParticipationsAsync()).Should().BeEmpty();
        (await RowsAsync(user.Id)).Should().BeEmpty();
        (await _sut.UndoNotAttendingAsync(user.Id, E(2026))).Should().BeFalse();
    }

    [HumansFact]
    public async Task Read_ClearedRow_IsUnknown()
    {
        var user = SeedUser();
        _db.EventParticipations.Add(new TicketRow
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Year = 2026,
            Source = ParticipationSource.UserDeclared,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        (await _queries.GetParticipationsAsync(user.Id)).Should().BeEmpty();
        (await _queries.GetAllParticipationsAsync()).Should().BeEmpty();
        (await _sut.UndoNotAttendingAsync(user.Id, E(2026))).Should().BeFalse();

        await _sut.RecordParticipationAsync(user.Id, E(2026), ParticipationStatus.Ticketed, null);

        (await _queries.GetParticipationsAsync(user.Id)).Should().ContainSingle()
            .Which.Status.Should().Be(ParticipationStatus.Ticketed);
    }

    [HumansFact]
    public async Task Writes_NeverDowngradeRecordedAttendance()
    {
        var user = SeedUser((2026, ParticipationStatus.Attended, ParticipationSource.TicketSync));

        (await _sut.DeclareNotAttendingAsync(user.Id, E(2026))).Should().BeFalse();
        await _sut.RemoveTicketSyncParticipationAsync(user.Id, E(2026));
        await _sut.RecordParticipationAsync(user.Id, E(2026), ParticipationStatus.Ticketed, null);

        (await _queries.GetParticipationsAsync(user.Id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Status = ParticipationStatus.Attended, CheckedInAt = (Instant?)Earlier },
            o => o.ExcludingMissingMembers());
    }

    [HumansFact]
    public async Task UndoCheckIn_RevertsOnlyAnAttendedRow_ToTicketed()
    {
        var user = SeedUser((2026, ParticipationStatus.Attended, ParticipationSource.TicketSync),
            (2025, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared));

        (await _sut.UndoCheckInAsync(user.Id, E(2026))).Should().BeTrue();
        (await _sut.UndoCheckInAsync(user.Id, E(2026))).Should().BeFalse();
        (await _sut.UndoCheckInAsync(user.Id, E(2025))).Should().BeFalse();
        (await _sut.UndoCheckInAsync(user.Id, E(2024))).Should().BeFalse();

        var rows = await RowsAsync(user.Id);
        rows.Single(r => r.Year == 2026).Should().BeEquivalentTo(
            new { Status = ParticipationStatus.Ticketed, Source = ParticipationSource.TicketSync, CheckedInAt = (Instant?)null },
            o => o.ExcludingMissingMembers());
        rows.Single(r => r.Year == 2025).Status.Should().Be(ParticipationStatus.NotAttending);
    }

    [HumansFact]
    public async Task Declare_ThenUndo_LeavesNothing()
    {
        var user = SeedUser();

        (await _sut.DeclareNotAttendingAsync(user.Id, E(2026))).Should().BeTrue();
        (await _queries.GetParticipationsAsync(user.Id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Status = ParticipationStatus.NotAttending, Source = ParticipationSource.UserDeclared, DeclaredAt = (Instant?)Now },
            o => o.ExcludingMissingMembers());

        (await _sut.UndoNotAttendingAsync(user.Id, E(2026))).Should().BeTrue();
        (await RowsAsync(user.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Backfill_Repeated_AuditsNothing()
    {
        var user = SeedUser();
        var attended = SeedUser((2025, ParticipationStatus.Attended, ParticipationSource.TicketSync));
        var actorId = Guid.NewGuid();
        List<(Guid UserId, ParticipationStatus Status)> entries =
        [
            (user.Id, ParticipationStatus.Ticketed), (user.Id, ParticipationStatus.NoShow),
            (attended.Id, ParticipationStatus.NotAttending),
        ];

        (await _sut.BackfillParticipationsAsync(E(2025), entries, actorId)).Should().Be(1);

        await _audit.Received(1).LogAsync(TicketsAuditActions.ParticipationBackfilled, nameof(User), user.Id,
            Arg.Is<string>(d => d.Contains("NoShow", StringComparison.Ordinal) && d.Contains("2025", StringComparison.Ordinal)),
            actorId);
        _audit.ReceivedCalls().Should().HaveCount(1);
        (await _queries.GetParticipationsAsync(attended.Id)).Single().Status.Should().Be(ParticipationStatus.Attended);

        (await _sut.BackfillParticipationsAsync(E(2025), entries, actorId)).Should().Be(0);
        _audit.ReceivedCalls().Should().HaveCount(1);
    }

    [HumansFact]
    public async Task Merge_BothUsersRows_FoldByPrecedence()
    {
        var source = SeedUser(
            (2024, ParticipationStatus.Attended, ParticipationSource.TicketSync),
            (2025, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared),
            (2023, ParticipationStatus.Attended, ParticipationSource.TicketSync));
        var target = SeedUser(
            (2024, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared),
            (2025, ParticipationStatus.Ticketed, ParticipationSource.TicketSync));

        await _sut.ReassignAsync(source.Id, target.Id, Guid.NewGuid(), Now, CancellationToken.None);

        (await _queries.GetParticipationsAsync(target.Id)).Select(p => (p.Year, p.Status)).Should().BeEquivalentTo(
        [
            (2023, ParticipationStatus.Attended),
            (2024, ParticipationStatus.Attended),
            (2025, ParticipationStatus.Ticketed),
        ]);
        (await _queries.GetParticipationsAsync(source.Id)).Should().BeEmpty();
        (await RowsAsync(source.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Export_CarriesTicketsRows_AsAList()
    {
        var user = SeedUser((2025, ParticipationStatus.Attended, ParticipationSource.TicketSync));
        var none = SeedUser();

        var slice = (await _sut.ContributeForUserAsync(user.Id, CancellationToken.None)).Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(EventParticipationService.EventParticipationsSlice);
        slice.Data.Should().BeEquivalentTo(new[] { new { Year = 2025, Status = "Attended", Source = "TicketSync" } },
            o => o.ExcludingMissingMembers());
        (await _sut.ContributeForUserAsync(none.Id, CancellationToken.None)).Single().Data
            .Should().BeAssignableTo<System.Collections.IEnumerable>().Which.Cast<object>().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Erase_Rows_AreRetained()
    {
        var user = SeedUser();
        await _sut.DeclareNotAttendingAsync(user.Id, E(2026));

        await _sut.EraseForUserAsync(user.Id, CancellationToken.None);

        _sut.ErasureDeclaration[EventParticipationService.EventParticipationsSlice].Should().StartWith("Retained");
        (await RowsAsync(user.Id)).Should().ContainSingle();
    }

    [HumansFact]
    public async Task StampEventIds_LegacyRows_GetTheirYearsEvent()
    {
        var user = SeedUser(
            (2025, ParticipationStatus.Attended, ParticipationSource.TicketSync),
            (2019, ParticipationStatus.Attended, ParticipationSource.AdminBackfill));

        (await _sut.GetEventIdPlanAsync()).Select(p => (p.Year, p.Event.Id)).Should().Equal((2025, E(2025)));
        (await _sut.StampEventIdsAsync()).Should().Be(1);

        var rows = await RowsAsync(user.Id);
        rows.Single(r => r.Year == 2025).EventSettingsId.Should().Be(E(2025));
        rows.Single(r => r.Year == 2019).EventSettingsId.Should().BeNull();
    }

    [HumansFact]
    public void PickEventForYear_SeveralEvents_PicksEarliestLiveOne()
    {
        var deleted = BurnFixtures.Burn(id: Guid.NewGuid(), gateOpeningDate: new LocalDate(2026, 3, 1))
            with
        { Status = EventSettingsStatus.Deleted };
        var first = BurnFixtures.Burn(id: Guid.NewGuid(), gateOpeningDate: new LocalDate(2026, 5, 1));
        var second = BurnFixtures.Burn(id: Guid.NewGuid(), gateOpeningDate: new LocalDate(2026, 8, 1));

        EventParticipationService.PickEventForYear([second, deleted, first], 2026).Should().Be(first);
    }

    [HumansFact]
    public void UserParts_IncludeTheOnsiteChipOnTheProfile()
    {
        ((IUserPart)new Section()).Parts().Should().Contain(
            new UserPart(UserPartSlots.Profile, typeof(OnsiteChipViewComponent), Weight: 10));
    }

    [HumansTheory]
    [InlineData(ProfileCardViewMode.Self, false, true, true)]
    [InlineData(ProfileCardViewMode.Self, false, false, false)]
    [InlineData(ProfileCardViewMode.Public, false, false, false)]
    [InlineData(ProfileCardViewMode.Public, true, false, true)]
    [InlineData(ProfileCardViewMode.Admin, false, true, false)]
    public async Task OnsiteChip_OtherViewerWithoutPolicy_RendersNothing(
        ProfileCardViewMode mode, bool viewerPassesPolicy, bool inHoldings, bool renders)
    {
        var userId = Guid.NewGuid();
        var tickets = Substitute.For<ITicketService>();
        tickets.GetParticipationsAsync(userId, Arg.Any<CancellationToken>()).Returns(
        [
            new EventParticipationInfo(userId, E(2025), 2025, ParticipationStatus.Attended, ParticipationSource.TicketSync, null, Earlier),
            new EventParticipationInfo(userId, E(2026), 2026, ParticipationStatus.Attended, ParticipationSource.TicketSync, null, Now),
        ]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetActiveEventSettings()
            .Returns(BurnFixtures.Burn(id: E(2026), year: 2026));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), TicketsPolicies.Read)
            .Returns(viewerPassesPolicy ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        var component = WithContext(new OnsiteChipViewComponent(tickets, settings, authorization));

        var result = await component.InvokeAsync(userId, mode, inHoldings);

        if (renders)
            result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model.Should().Be(Now);
        else
            result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
    }

    [HumansFact]
    public async Task OnsiteChip_NoCheckInThisEvent_RendersNothing()
    {
        var userId = Guid.NewGuid();
        var tickets = Substitute.For<ITicketService>();
        tickets.GetParticipationsAsync(userId, Arg.Any<CancellationToken>()).Returns(
            [new EventParticipationInfo(userId, E(2026), 2026, ParticipationStatus.Ticketed, ParticipationSource.TicketSync, null, null)]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetActiveEventSettings()
            .Returns(BurnFixtures.Burn(id: E(2026), year: 2026));
        var component = WithContext(new OnsiteChipViewComponent(tickets, settings, Substitute.For<IAuthorizationService>()));

        (await component.InvokeAsync(userId, ProfileCardViewMode.Self, inHoldings: true))
            .Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Declaration_SignedInMember_UsesActiveEvent(bool declared)
    {
        var user = SeedUser();
        var participations = Substitute.For<IEventParticipationManagement>();
        participations.DeclareNotAttendingAsync(user.Id, E(2026), Arg.Any<CancellationToken>()).Returns(declared);
        participations.UndoNotAttendingAsync(user.Id, E(2026), Arg.Any<CancellationToken>()).Returns(false);
        var controller = NewController(user.Id, participations, activeYear: 2026);

        (await controller.DeclareNotAttending()).Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/");
        await participations.Received(1).DeclareNotAttendingAsync(user.Id, E(2026), Arg.Any<CancellationToken>());
        controller.TempData[declared ? TempDataKeys.SuccessMessage : TempDataKeys.ErrorMessage]
            .Should().Be(declared ? "Tickets_NotAttending_Declared" : "Tickets_NotAttending_AlreadyAttended");
        controller.TempData.ContainsKey(declared ? TempDataKeys.ErrorMessage : TempDataKeys.SuccessMessage)
            .Should().BeFalse();

        await controller.UndoNotAttending();
        controller.TempData[TempDataKeys.ErrorMessage].Should().Be("Tickets_NotAttending_UndoFailed");
    }

    [HumansFact]
    public async Task Declaration_WithoutAnActiveEvent_WritesNothing()
    {
        var user = SeedUser();
        var participations = Substitute.For<IEventParticipationManagement>();
        var controller = NewController(user.Id, participations, activeYear: null);

        await controller.DeclareNotAttending();

        await participations.DidNotReceiveWithAnyArgs().DeclareNotAttendingAsync(default, default);
        controller.TempData[TempDataKeys.ErrorMessage].Should().Be("Tickets_NotAttending_NoActiveEvent");
    }

    private TicketParticipationController NewController(
        Guid userId, IEventParticipationManagement participations, int? activeYear)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetActiveEventSettings()
            .Returns(activeYear is { } year ? BurnFixtures.Burn(id: E(year), year: year) : null);
        var localizer = Substitute.For<IStringLocalizer<TicketsResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString((string)call[0], (string)call[0]));
        var controller = new TicketParticipationController(
            participations, settings, _users, localizer, NullLogger<TicketParticipationController>.Instance);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
        };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static T WithContext<T>(T component) where T : ViewComponent
    {
        component.ViewComponentContext = new ViewComponentContext
        {
            ViewContext = new ViewContext
            {
                HttpContext = new DefaultHttpContext(),
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
            },
        };
        return component;
    }
}
