using AwesomeAssertions;
using Humans.MailerLite.Services;
using Humans.MailingList.Contracts;
using NSubstitute;

namespace Humans.MailerLite.Tests.Services;

public class MailerLiteGroupAudienceTests
{
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_ReadsMembersFromMailingList()
    {
        var member = Guid.NewGuid();
        var mailingList = Substitute.For<IMailingListService>();
        mailingList.GetAudiences().Returns([new MailingListAudience("has-ticket", "Ticket holders")]);
        mailingList.GetMemberUserIdsAsync("has-ticket", Arg.Any<CancellationToken>())
            .Returns(new HashSet<Guid> { member });

        var audience = new MailerLiteGroupAudience(mailingList, "has-ticket", "Humans - Has Ticket");

        (await audience.ComputeMemberUserIdsAsync(CancellationToken.None)).Should().Equal(member);
        audience.DisplayName.Should().Be("Ticket holders");
        audience.MailerLiteGroupName.Should().Be("Humans - Has Ticket");
    }
}
