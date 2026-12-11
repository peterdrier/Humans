using AwesomeAssertions;
using Humans.Shifts.Contracts;
using Humans.MailerLite.Tests.Infrastructure;
using Humans.MailerLite.Services.Audiences;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.MailerLite.Tests.Audiences;

public class HasShiftAudienceTests
{
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_ReturnsUsersWithHasShiftTrue()
    {
        var userA = Guid.NewGuid(); // Confirmed   → IN
        var userB = Guid.NewGuid(); // Pending     → IN
        var userC = Guid.NewGuid(); // Cancelled   → OUT
        var userD = Guid.NewGuid(); // no signups  → OUT

        var audience = NewAudience(new Dictionary<Guid, ShiftUserSummary>
        {
            [userA] = ViewWith(SignupStatus.Confirmed),
            [userB] = ViewWith(SignupStatus.Pending),
            [userC] = ViewWith(SignupStatus.Cancelled),
            [userD] = ShiftUserSummary.Empty(),
        });

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([userA, userB]);
    }

    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_NoUsers_ReturnsEmpty()
    {
        var audience = NewAudience(new Dictionary<Guid, ShiftUserSummary>());

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEmpty();
    }

    [HumansFact]
    public void Metadata_UsesHumansPrefix()
    {
        var audience = NewAudience(new Dictionary<Guid, ShiftUserSummary>());
        audience.Key.Should().Be("has-shift");
        audience.MailerLiteGroupName.Should().Be("Humans - Has Shift");
    }

    private static HasShiftAudience NewAudience(IReadOnlyDictionary<Guid, ShiftUserSummary> viewsByUser)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns(viewsByUser.Keys
                .Select(id => UserInfoFixtures.FromUser(new User { Id = id }))
                .ToList());

        var shiftView = Substitute.For<IShiftView>();
        shiftView.GetUsersAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, ShiftUserSummary>>(viewsByUser));

        return new HasShiftAudience(shiftView, users, MarketingPreferenceStubs.For());
    }

    private static ShiftUserSummary ViewWith(SignupStatus status) =>
        ShiftFixtures.UserSummary([ShiftFixtures.Signup(status: status)]);
}
