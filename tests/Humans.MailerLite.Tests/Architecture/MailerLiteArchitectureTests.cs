using AwesomeAssertions;
using Humans.Email.Contracts;
using Humans.MailerLite.Domain;
using Humans.MailerLite.Services;
using Humans.MailingList.Contracts;
using Humans.Shifts.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.MailerLite.Tests.Architecture;

public class MailerLiteArchitectureTests
{
    [HumansFact]
    public void Groups_AllNames_UseHumansPrefix()
    {
        MailerLiteGroupAudience.Groups.Should().AllSatisfy(g => g.GroupName.Should().StartWith("Humans - "));
    }

    [HumansFact]
    public void Groups_Mapping_HasNoCollisions()
    {
        var groups = MailerLiteGroupAudience.Groups;

        groups.Select(g => g.AudienceKey).Should().OnlyHaveUniqueItems("audience keys collide");
        groups.Select(g => g.GroupName).Should().OnlyHaveUniqueItems("audience group names collide");
        groups.Select(g => g.AudienceKey).Should().NotContain(MailerLiteSyncKeys.Reconciliation,
            "the import's sync-state row owns that key");
    }

    // An audience MailingList adds but MailerLite doesn't map would silently never be pushed.
    [HumansFact]
    public void Groups_Keys_MatchEveryMailingListAudience()
    {
        var services = new ServiceCollection();
        new MailingList.Section().Register(services, new ConfigurationBuilder().Build());
        services.AddSingleton(Substitute.For<IUserService>());
        services.AddSingleton(Substitute.For<ITicketService>());
        services.AddSingleton(Substitute.For<IShiftView>());
        services.AddSingleton(Substitute.For<ICommunicationPreferenceService>());
        using var scope = services.BuildServiceProvider().CreateScope();

        var audienceKeys = scope.ServiceProvider.GetRequiredService<IMailingListService>().GetAudiences().Select(a => a.Key);

        MailerLiteGroupAudience.Groups.Select(g => g.AudienceKey).Should().BeEquivalentTo(audienceKeys);
    }
}
