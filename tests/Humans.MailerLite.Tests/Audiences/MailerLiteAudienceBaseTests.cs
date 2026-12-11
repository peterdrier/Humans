using Humans.Email.Contracts;
using AwesomeAssertions;
using Humans.MailerLite.Services.Audiences;
using Humans.MailerLite.Tests.Infrastructure;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.MailerLite.Tests.Audiences;

public class MailerLiteAudienceBaseTests
{
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_MarketingOptOut_IsExcluded()
    {
        var optedIn = Guid.NewGuid();   // Marketing OptedOut false → kept
        var noPref = Guid.NewGuid();    // no Marketing preference  → kept
        var optedOut = Guid.NewGuid();  // Marketing OptedOut true  → removed

        var audience = new FakeAudience(
            [optedIn, noPref, optedOut],
            MarketingPreferenceStubs.For((optedIn, false), (optedOut, true)));

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([optedIn, noPref]);
    }

    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_DeletionPending_IsExcluded()
    {
        var staying = Guid.NewGuid();
        var leaving = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>
            {
                [staying] = UserFixtures.MakeUserInfo(staying),
                [leaving] = UserFixtures.MakeUserInfo(leaving) with { DeletionRequestedAt = Instant.FromUtc(2026, 12, 1, 0, 0) },
            });

        var audience = new FakeAudience([staying, leaving], MarketingPreferenceStubs.For(), users);

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([staying]);
    }

    // Which ids survive with no opt-outs is already covered by the test above; the branch
    // only this test reaches is the no-copy one — with nothing to exclude, the base hands
    // back the subclass's own set rather than rebuilding it.
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_NoOptOuts_ReturnsRawSet()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var raw = new HashSet<Guid> { a, b };

        var audience = new FakeAudience(raw, MarketingPreferenceStubs.For((b, false)));

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeSameAs(raw,
            "with no opted-out users there is nothing to exclude, so the base returns the raw set");
    }

    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_EmptyRaw_DoesNotEnumerateUsers()
    {
        var prefs = Substitute.For<ICommunicationPreferenceService>();
        var audience = new FakeAudience([], prefs);

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEmpty();
        prefs.ReceivedCalls().Should().BeEmpty();
    }

    private static IUserService NoPendingDeletions()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        return users;
    }

    private sealed class FakeAudience(HashSet<Guid> raw, ICommunicationPreferenceService prefs, IUserService? users = null)
        : MailerLiteAudienceBase(users ?? NoPendingDeletions(), prefs)
    {
        public override string Key => "fake";
        public override string DisplayName => "Fake";
        public override string MailerLiteGroupName => "Humans - Fake";

        protected override Task<IReadOnlySet<Guid>> ComputeRawMemberUserIdsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlySet<Guid>>(raw);
    }
}
