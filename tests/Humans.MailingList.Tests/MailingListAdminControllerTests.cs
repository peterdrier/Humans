using AwesomeAssertions;
using Humans.MailingList.Controllers;
using Humans.MailingList.Models;
using Humans.MailingList.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace Humans.MailingList.Tests;

public class MailingListAdminControllerTests
{
    [HumansFact]
    public async Task Audience_ProjectsSegmentationForTheSelectedYear()
    {
        var audience = Substitute.For<IAudienceSegmentationService>();
        audience.GetAudienceSegmentationAsync(2026, Arg.Any<CancellationToken>())
            .Returns(new AudienceSegmentation(10, 6, 8, 5, 1, [2025, 2026], 2026));
        var controller = new MailingListAdminController(Substitute.For<IUserService>(), audience);

        var result = await controller.Audience(2026);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeOfType<AudienceSegmentationViewModel>().Subject;
        model.TotalAccounts.Should().Be(10);
        model.WithTicket.Should().Be(6);
        model.WithProfile.Should().Be(8);
        model.WithBoth.Should().Be(5);
        model.WithNeither.Should().Be(1);
        model.AvailableYears.Should().Equal(2026, 2025);
        model.SelectedYear.Should().Be(2026);
    }
}
