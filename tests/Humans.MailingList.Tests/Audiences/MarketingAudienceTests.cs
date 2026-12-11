using AwesomeAssertions;
using Humans.MailingList.Tests.Infrastructure;
using Humans.MailingList.Services.Audiences;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.MailingList.Tests.Audiences;

public class MarketingAudienceTests
{
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_ReturnsOnlyExplicitMarketingOptIns()
    {
        var optedIn = Guid.NewGuid();     // OptedOut=false → IN
        var optedOut = Guid.NewGuid();    // OptedOut=true  → OUT
        var noPrefRow = Guid.NewGuid();   // no row         → OUT (default off)

        var audience = NewAudience(
            [User(optedIn), User(optedOut), User(noPrefRow)],
            (optedIn, false), (optedOut, true));

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([optedIn]);
    }

    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_NoUsers_ReturnsEmpty()
    {
        var audience = NewAudience([]);

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEmpty();
    }

    [HumansFact]
    public void Key_IsStable()
    {
        var audience = NewAudience([]);
        audience.Key.Should().Be("marketing");
    }

    private static MarketingAudience NewAudience(
        IReadOnlyList<UserInfo> userInfos, params (Guid UserId, bool OptedOut)[] marketing)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(userInfos);
        return new MarketingAudience(users, MarketingPreferenceStubs.For(marketing));
    }

    private static UserInfo User(Guid userId) =>
        UserFixtures.MakeUserInfo(userId);
}
