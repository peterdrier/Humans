using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.EarlyEntry.Contracts;
using Humans.EarlyEntry.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;
using NSubstitute;

namespace Humans.EarlyEntry.Tests.ViewComponents;

public sealed class EarlyEntryCardViewComponentTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private readonly IEarlyEntryService _earlyEntry = Substitute.For<IEarlyEntryService>();

    [HumansFact]
    public async Task InvokeAsync_OwnProfileWithGrant_ShowsEarliestDate()
    {
        var date = new LocalDate(2027, 6, 24);
        _earlyEntry.GetForUserAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(new EarlyEntryRosterRow(UserId, date, ["Shift: Gate", "Camp: Lotus"], HasMultiple: true));

        var result = await new EarlyEntryCardViewComponent(_earlyEntry).InvokeAsync(UserId, ProfileCardViewMode.Self);

        result.Should().BeOfType<ViewViewComponentResult>()
            .Which.ViewData!.Model.Should().Be(date);
    }

    [HumansFact]
    public async Task InvokeAsync_NoGrant_RendersNothing()
    {
        _earlyEntry.GetForUserAsync(UserId, Arg.Any<CancellationToken>()).Returns((EarlyEntryRosterRow?)null);

        var result = await new EarlyEntryCardViewComponent(_earlyEntry).InvokeAsync(UserId, ProfileCardViewMode.Self);

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
    }

    [HumansFact]
    public async Task InvokeAsync_OtherViewer_RendersNothing()
    {
        var result = await new EarlyEntryCardViewComponent(_earlyEntry).InvokeAsync(UserId, ProfileCardViewMode.Admin);

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        await _earlyEntry.DidNotReceiveWithAnyArgs().GetForUserAsync(default, default);
    }
}
