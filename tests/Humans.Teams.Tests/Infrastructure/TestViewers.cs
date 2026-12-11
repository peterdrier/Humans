using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Teams.Tests.Infrastructure;

internal static class TestViewers
{
    /// <summary>Everyone the team pages ask about has a profile, so a signed-in caller sees the member view.</summary>
    public static IUserService WithProfiles()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(call.ArgAt<Guid>(0))));
        return users;
    }
}
