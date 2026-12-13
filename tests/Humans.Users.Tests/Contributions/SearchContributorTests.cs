using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Users.Contracts;
using Humans.Users.ViewComponents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;

namespace Humans.Users.Tests.Contributions;

/// <summary>
/// Pinned here and nowhere else: the Humans category's field mask, the global search's only search-time privacy
/// filter, on text and GUID queries alike. The Users.Read roles get <see cref="PersonSearchFields.AdminAll"/>;
/// everyone else <see cref="PersonSearchFields.PublicAll"/>.
/// </summary>
public sealed class SearchContributorTests
{
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();

    [HumansTheory]
    [InlineData("Kitchen")]
    [InlineData("4b0b5f8e-61a4-4c7e-9e5f-2f2a1c1d0b11")]
    public async Task Category_Member_AsksForPublicFieldsOnly(string query)
    {
        _caller.AsUser(Guid.NewGuid());

        await Category().SearchAsync(Services(), query, CancellationToken.None);

        await _users.Received(1).SearchUsersAsync(
            query, PersonSearchFields.PublicAll, int.MaxValue, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Category_Anonymous_AsksForPublicFieldsOnly()
    {
        await Category().SearchAsync(Services(), "Kitchen", CancellationToken.None);

        await _users.Received(1).SearchUsersAsync(
            "Kitchen", PersonSearchFields.PublicAll, int.MaxValue, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(UsersRoles.UsersAdmin)]
    [InlineData(RoleNames.Board)]
    [InlineData(RoleNames.Admin)]
    public async Task Category_UsersReadRole_AsksForAdminFields(string role)
    {
        var userId = Guid.NewGuid();
        _caller.AsUser(userId);
        _roles.GetActiveForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns([new SystemRoleSnapshot(role, null)]);

        await Category().SearchAsync(Services(), "Kitchen", CancellationToken.None);

        await _users.Received(1).SearchUsersAsync(
            "Kitchen", PersonSearchFields.AdminAll, int.MaxValue, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Category_MatchContext_SortsByBurnerName()
    {
        var human = new HumanSearchResult(
            Guid.NewGuid(), "Sparkle", null, "Bio", "…builds <em>kitchens</em>…", null, 40);
        _users.SearchUsersAsync(Arg.Any<string>(), Arg.Any<PersonSearchFields>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<HumanSearchResult>>([human]));
        var services = Services();

        var category = Category();
        var hits = await category.SearchAsync(services, "kitchen", CancellationToken.None);

        category.Label(services).Should().Be("Humans");
        category.ResultComponent.Should().Be<UserSearchResultViewComponent>();
        hits.Should().ContainSingle().Which.Should().Be(
            new SearchHit(human.UserId, "Sparkle", 40, "Bio", "…builds <em>kitchens</em>…"));
    }

    private static SearchCategory Category() =>
        ((ISearchContributor)new Section()).Categories().Should().ContainSingle().Subject;

    private ServiceProvider Services()
    {
        var localizer = Substitute.For<IStringLocalizer<UsersResource>>().AddFormatting();
        localizer["Users_Search_Category"].Returns(new LocalizedString("Users_Search_Category", "Humans"));
        return new ServiceCollection().AddSingleton(_users).AddSingleton(localizer)
            .AddSingleton<ICurrentUserContext>(_caller).AddSingleton(_roles).BuildServiceProvider();
    }
}
