using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Interfaces;
using Humans.Teams.Services;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;
using Humans.Teams.ViewComponents;

namespace Humans.Teams.Tests.Contributions;

public sealed class SearchContributorTests
{
    [HumansFact]
    public async Task Category_ViewerSearch_PassesHitsThrough()
    {
        var id = Guid.NewGuid();
        var viewerId = Guid.NewGuid();
        var service = Substitute.For<ITeamPageService>();
        service.SearchAsync(viewerId, "Kitchen", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TeamSearchHit>>([new TeamSearchHit(id, "Kitchen", 80)]));
        var currentUser = Substitute.For<ICurrentUserContext>();
        currentUser.UserId.Returns(viewerId);
        var localizer = Substitute.For<IStringLocalizer<TeamsResource>>().AddFormatting();
        localizer["Teams_Search_Category"].Returns(new LocalizedString("Teams_Search_Category", "Teams"));
        var services = new ServiceCollection().AddSingleton(service).AddSingleton(currentUser).AddSingleton(localizer).BuildServiceProvider();

        var category = ((ISearchContributor)new Section()).Categories().Should().ContainSingle().Subject;
        var hits = await category.SearchAsync(services, "Kitchen", CancellationToken.None);

        category.Label(services).Should().Be("Teams");
        category.ResultComponent.Should().Be<TeamsSearchResultViewComponent>();
        hits.Should().ContainSingle().Which.Should().Be(new SearchHit(id, "Kitchen", 80));
    }
}
