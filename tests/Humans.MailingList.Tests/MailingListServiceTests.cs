using AwesomeAssertions;
using Humans.Email.Contracts;
using Humans.MailingList.Contracts;
using Humans.MailingList.Services;
using Humans.MailingList.Services.Audiences;
using Humans.MailingList.Tests.Infrastructure;
using Humans.Shifts.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.MailingList.Tests;

public class MailingListServiceTests
{
    // Providers key their sync state by these, so a rename or reorder is a behavior change.
    [HumansFact]
    public void GetAudiences_RegisteredSection_ListsStableKeysInPushOrder()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());
        services.AddSingleton(Substitute.For<IUserService>());
        services.AddSingleton(Substitute.For<ITicketService>());
        services.AddSingleton(Substitute.For<IShiftView>());
        services.AddSingleton(Substitute.For<ICommunicationPreferenceService>());
        using var scope = services.BuildServiceProvider().CreateScope();

        var audiences = scope.ServiceProvider.GetRequiredService<IMailingListService>().GetAudiences();

        audiences.Select(a => a.Key).Should().Equal(
            "ticket-no-shifts", "has-shift", "has-shift-setup", "has-shift-event", "has-shift-strike",
            "has-ticket", "marketing", "marketing-no-ticket");
    }

    [HumansFact]
    public async Task GetMemberUserIdsAsync_KnownKey_ReturnsThatAudiencesMembers()
    {
        var member = Guid.NewGuid();
        var sut = new MailingListService([new FakeAudience("a", []), new FakeAudience("b", [member])]);

        var members = await sut.GetMemberUserIdsAsync("b");

        members.Should().Equal(member);
    }

    [HumansFact]
    public async Task GetMemberUserIdsAsync_UnknownKey_Throws()
    {
        var sut = new MailingListService([new FakeAudience("a", [])]);

        var act = () => sut.GetMemberUserIdsAsync("missing");

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    private sealed class FakeAudience(string key, HashSet<Guid> members)
        : AudienceBase(NoPendingDeletions(), MarketingPreferenceStubs.For())
    {
        public override string Key => key;
        public override string DisplayName => key;

        protected override Task<IReadOnlySet<Guid>> ComputeRawMemberUserIdsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlySet<Guid>>(members);

        private static IUserService NoPendingDeletions()
        {
            var users = Substitute.For<IUserService>();
            users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<Guid, UserInfo>());
            return users;
        }
    }
}
