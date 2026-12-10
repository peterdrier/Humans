using System.Security.Claims;
using AwesomeAssertions;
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

    private EarlyEntryRosterController BuildSut()
    {
        var ctrl = new EarlyEntryRosterController(_earlyEntryService, _userService);

        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([], "test"));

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
        var result = await ctrl.Index();

        var view = result.Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeAssignableTo<IReadOnlyList<EarlyEntryRosterRowVm>>().Subject;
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
        var result = await ctrl.Index();

        var model = result.Should().BeOfType<ViewResult>().Subject
            .Model.Should().BeAssignableTo<IReadOnlyList<EarlyEntryRosterRowVm>>().Subject;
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
        var result = await ctrl.Index();

        var view = result.Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeAssignableTo<IReadOnlyList<EarlyEntryRosterRowVm>>().Subject;
        model[0].LegalName.Should().Be("Jean Dupont");
    }

    private static UserInfo MakeUserInfo(Guid userId, string burner, string first, string last) =>
        UserInfo.Create(
            user: new User
            {
                Id = userId,
                DisplayName = burner,
                PreferredLanguage = "en",
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                BurnerName = burner,
                FirstName = first,
                LastName = last
            },
            userEmails: [],
            externalLogins: [],
            profile: UserFixtures.Profile());
}
