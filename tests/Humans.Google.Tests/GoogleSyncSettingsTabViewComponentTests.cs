using Humans.Google.Domain;
using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Google.Services;
using Humans.Google.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;
using NSubstitute;

namespace Humans.Google.Tests;

public sealed class GoogleSyncSettingsTabViewComponentTests
{
    [HumansFact]
    public async Task InvokeAsync_Settings_RendersCurrentValues()
    {
        using var culture = new CultureScope("en");
        var updaterId = Guid.NewGuid();
        var settings = Substitute.For<ISyncSettingsService>();
        settings.GetAllAsync(Arg.Any<CancellationToken>()).Returns(new List<SyncServiceSettingsInfo>
        {
            new(SyncServiceType.GoogleDrive, SyncMode.AddOnly,
                Instant.FromUtc(2026, 1, 1, 0, 0), updaterId),
        });

        var sut = new GoogleSyncSettingsTabViewComponent(settings);

        var result = await sut.InvokeAsync();
        var model = ((ViewViewComponentResult)result).ViewData!.Model!;
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(updaterId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = updaterId, BurnerName = "Updater" }, [], [], null));
        var html = await GoogleIdentityViewTests.RenderAsync(
            "/Views/Shared/Components/GoogleSyncSettingsTab/Default.cshtml", model, users);

        html.Should().Contain("Google Drive")
            .And.Contain("value=\"AddOnly\" selected=\"selected\"")
            .And.Contain(Instant.FromUtc(2026, 1, 1, 0, 0).ToDateTimeUtc().ToDateTime())
            .And.Contain("Updater");
    }
}
