using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Xunit;
using Humans.Base.Configuration;
using Humans.Email.Controllers;
using Humans.Email.Models;
using Humans.Email.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NodaTime;

namespace Humans.Email.Tests;

public sealed class EmailOutboxDashboardTests
{
    [HumansFact]
    public async Task EmailOutbox_Dashboard_UsesConfiguredBatchSize()
    {
        var outbox = Substitute.For<IEmailOutboxManagement>();
        outbox.GetOutboxStatsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new EmailOutboxStats(0, 0, 0, 0, false, []));
        var day = new LocalDate(2026, 8, 15);
        outbox.GetDailySendCountsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new DailySendCountsDto(
                [new DailySendCountRow(day, 3, 1), new DailySendCountRow(day.PlusDays(1), 5, 0)], []));
        var controller = new EmailController(
            Substitute.For<IUserService>(), outbox, NullLogger<EmailController>.Instance,
            Options.Create(new EmailSettings { OutboxBatchSize = 37 }))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.EmailOutbox();

        var model = result.Should().BeOfType<ViewResult>().Subject.Model
            .Should().BeOfType<EmailOutboxViewModel>().Subject;
        model.OutboxBatchSize.Should().Be(37);
        model.DailyCounts.Select(r => r.Date).Should().Equal(day.PlusDays(1), day);
    }
}
