using System.Security.Claims;
using AwesomeAssertions;
using ClosedXML.Excel;
using Humans.Audit.Contracts;
using Humans.EarlyEntry.Contracts;
using Humans.EarlyEntry.Controllers;
using Humans.EarlyEntry.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.EarlyEntry.Tests.Controllers;

public class EarlyEntryRosterControllerTests
{
    private readonly IEarlyEntryService _earlyEntryService = Substitute.For<IEarlyEntryService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();

    public EarlyEntryRosterControllerTests() =>
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());

    private EarlyEntryRosterController BuildSut(Guid? actorId = null)
    {
        var ctrl = new EarlyEntryRosterController(_earlyEntryService, new EarlyEntryRosterXlsxBuilder(_audit, _userService), _userService);

        var http = new DefaultHttpContext();
        Claim[] claims = actorId is { } id ? [new Claim(ClaimTypes.NameIdentifier, id.ToString())] : [];
        http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        if (actorId is { } actor)
        {
            _userService.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
                .Returns(MakeUserInfo(actor, burner: "Gatekeeper", first: "Ana", last: "Ruiz"));
        }

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        var urlHelperFactory = Substitute.For<IUrlHelperFactory>();
        urlHelperFactory.GetUrlHelper(Arg.Any<ActionContext>())
            .Returns(Substitute.For<IUrlHelper>());
        services.AddSingleton(urlHelperFactory);
        http.RequestServices = services.BuildServiceProvider();

        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = http,
            ActionDescriptor = new Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor
            {
                ActionName = "Index",
            },
        };
        ctrl.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        ctrl.Url = Substitute.For<IUrlHelper>();
        return ctrl;
    }

    [HumansFact]
    public async Task Index_MultiSourceRow_KeepsSourceDetail()
    {
        var userId = Guid.NewGuid();
        var entryDate = new LocalDate(2026, 8, 25);

        _earlyEntryService.GetRosterAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EarlyEntryRosterRow>
            {
                new(userId, entryDate, ["Camp Alpha", "Build Shift"], HasMultiple: true),
            });

        var ctrl = BuildSut();
        var result = await ctrl.Index(null, null);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeOfType<EarlyEntryRosterPageVm>().Subject.Rows;
        model.Should().HaveCount(1);
        model[0].UserId.Should().Be(userId);
        model[0].HasMultiple.Should().BeTrue();
        model[0].Sources.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task Index_MixedDates_SortsByDateThenUser()
    {
        var early = new LocalDate(2026, 8, 20);
        var late = new LocalDate(2026, 8, 25);
        var lowId = new Guid("00000000-0000-0000-0000-000000000001");
        var highId = new Guid("00000000-0000-0000-0000-000000000002");

        _earlyEntryService.GetRosterAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EarlyEntryRosterRow>
            {
                new(highId, late, ["Camp Alpha"], HasMultiple: false),
                new(highId, early, ["Camp Alpha"], HasMultiple: false),
                new(lowId, late, ["Camp Alpha"], HasMultiple: false),
            });

        var ctrl = BuildSut();
        var result = await ctrl.Index(null, null);

        var model = result.Should().BeOfType<ViewResult>().Subject
            .Model.Should().BeOfType<EarlyEntryRosterPageVm>().Subject.Rows;
        model.Select(r => (r.EarliestEntryDate, r.UserId))
            .Should().Equal((early, highId), (late, lowId), (late, highId));
    }

    [HumansFact]
    public async Task Index_KnownUser_ShowsLegalName()
    {
        var userId = Guid.NewGuid();

        _earlyEntryService.GetRosterAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EarlyEntryRosterRow>
            {
                new(userId, new LocalDate(2026, 8, 25), ["Camp Alpha"], HasMultiple: false),
            });
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(MakeUserInfo(userId, burner: "Spark", first: "Jean", last: "Dupont"));

        var ctrl = BuildSut();
        var result = await ctrl.Index(null, null);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeOfType<EarlyEntryRosterPageVm>().Subject.Rows;
        model[0].LegalName.Should().Be("Jean Dupont");
    }

    [HumansFact]
    public async Task Index_DateRange_KeepsOnlyArrivalsInRange()
    {
        GivenArrivals(new LocalDate(2026, 8, 20), new LocalDate(2026, 8, 22), new LocalDate(2026, 8, 25));

        var page = await IndexPageAsync(new LocalDate(2026, 8, 21), new LocalDate(2026, 8, 24));

        page.Rows.Select(r => r.EarliestEntryDate).Should().Equal(new LocalDate(2026, 8, 22));
        page.Days.Select(d => d.Date).Should().Equal(new LocalDate(2026, 8, 22));
    }

    [HumansFact]
    public async Task Index_DateRange_OnSiteCountsEarlierArrivals()
    {
        GivenArrivals(new LocalDate(2026, 8, 20), new LocalDate(2026, 8, 20), new LocalDate(2026, 8, 22));

        var page = await IndexPageAsync(new LocalDate(2026, 8, 22), null);

        page.Days.Should().Equal(new EarlyEntryArrivalDay(new LocalDate(2026, 8, 22), Arriving: 1, OnSite: 3));
    }

    [HumansFact]
    public async Task Xlsx_DateRange_WritesRangeToBothSheets()
    {
        GivenArrivals(new LocalDate(2026, 8, 20), new LocalDate(2026, 8, 22));
        var actorId = Guid.NewGuid();
        var ctrl = BuildSut(actorId);

        var file = (await ctrl.Xlsx(new LocalDate(2026, 8, 22), null)).Should().BeOfType<FileContentResult>().Subject;

        file.FileDownloadName.Should().Be("early-entry-2026-08-22-to-end.xlsx");
        using var workbook = new XLWorkbook(new MemoryStream(file.FileContents));
        var arrivals = workbook.Worksheet("Arrivals by day");
        arrivals.Cell(2, 1).GetString().Should().Be("2026-08-22");
        arrivals.Cell(2, 4).GetValue<int>().Should().Be(2);
        workbook.Worksheet("Roster").RowsUsed().Should().HaveCount(2);
    }

    [HumansFact]
    public async Task Xlsx_RosterSheet_OmitsLegalName()
    {
        var userId = Guid.NewGuid();
        _earlyEntryService.GetRosterAsync(Arg.Any<CancellationToken>())
            .Returns([new EarlyEntryRosterRow(userId, new LocalDate(2026, 8, 20), ["Shift: Gate"], HasMultiple: false)]);
        var person = MakeUserInfo(userId, burner: "Sparkle", first: "Jean", last: "Dupont");
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(person);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [userId] = person });

        var file = (await BuildSut(Guid.NewGuid()).Xlsx(null, null)).Should().BeOfType<FileContentResult>().Subject;

        using var workbook = new XLWorkbook(new MemoryStream(file.FileContents));
        var cells = workbook.Worksheet("Roster").CellsUsed().Select(c => c.GetString()).ToList();
        cells.Should().Contain("Sparkle");
        cells.Should().NotContain(c => c.Contains("Dupont") || c == "Legal name");
    }

    [HumansFact]
    public async Task Xlsx_Download_RecordsAudit()
    {
        GivenArrivals(new LocalDate(2026, 8, 20));
        var actorId = Guid.NewGuid();

        await BuildSut(actorId).Xlsx(null, null);

        await _audit.Received(1).LogAsync(EarlyEntryAuditActions.EarlyEntryRosterExported, "EarlyEntry", Guid.Empty,
            Arg.Is<string>(d => d.Contains("1 people")), actorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    private void GivenArrivals(params LocalDate[] dates) =>
        _earlyEntryService.GetRosterAsync(Arg.Any<CancellationToken>())
            .Returns([.. dates.Select(d => new EarlyEntryRosterRow(Guid.NewGuid(), d, ["Shift: Gate"], HasMultiple: false))]);

    private async Task<EarlyEntryRosterPageVm> IndexPageAsync(LocalDate? from, LocalDate? to) =>
        (await BuildSut().Index(from, to)).Should().BeOfType<ViewResult>().Subject
            .Model.Should().BeOfType<EarlyEntryRosterPageVm>().Subject;

    private static UserInfo MakeUserInfo(Guid userId, string burner, string first, string last) =>
        UserInfo.Create(
            user: new User { Id = userId, DisplayName = burner, PreferredLanguage = "en", CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0), BurnerName = burner, FirstName = first, LastName = last },
            userEmails: [],
            externalLogins: [],
            profile: UserFixtures.Profile());
}
