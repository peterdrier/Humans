using AwesomeAssertions;
using Humans.MailingList.Services;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using NodaTime;
using NSubstitute;

namespace Humans.MailingList.Tests;

public class AudienceSegmentationServiceTests
{
    [HumansFact]
    public async Task AudienceYears_IncludeMatchedAttendeesWithoutMatchedBuyers()
    {
        var attendeeId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(new List<UserInfo>
        {
            UserInfoFixtures.FromUser(new User { Id = attendeeId }, profile: EmptyProfile()),
            UserInfoFixtures.FromUser(new User { Id = buyerId }),
            UserInfoFixtures.FromUser(new User { Id = Guid.NewGuid() }),
        });
        var tickets = Substitute.For<ITicketService>();
        tickets.GetTicketOrdersAsync(Arg.Any<CancellationToken>()).Returns(new List<TicketOrderInfo>
        {
            new(Guid.NewGuid(), null, 100m,
                TicketPaymentStatus.Paid, "event", Instant.FromUtc(2025, 1, 1, 0, 0), null, false,
                [new(Guid.NewGuid(), null, null, null, TicketAttendeeStatus.Valid, attendeeId)]),
            new(Guid.NewGuid(), null, 100m,
                TicketPaymentStatus.Paid, "event", Instant.FromUtc(2026, 1, 1, 0, 0), buyerId, true, []),
            new(Guid.NewGuid(), null, 100m,
                TicketPaymentStatus.Paid, "event", Instant.FromUtc(2024, 1, 1, 0, 0), null, false, []),
        });
        var service = new AudienceSegmentationService(users, tickets);

        var allTime = await service.GetAudienceSegmentationAsync(null);
        allTime.AvailableYears.Should().BeEquivalentTo(new[] { 2025, 2026 });
        allTime.WithTicket.Should().Be(2);
        allTime.WithBoth.Should().Be(1);
        allTime.WithNeither.Should().Be(1);

        var selected = await service.GetAudienceSegmentationAsync(2025);
        selected.AvailableYears.Should().BeEquivalentTo(allTime.AvailableYears);
        selected.SelectedYear.Should().Be(2025);
        selected.WithTicket.Should().Be(1);
        selected.WithBoth.Should().Be(1);
        selected.WithNeither.Should().Be(2);
    }

    private static ProfileInfo EmptyProfile() => new(
        Id: Guid.NewGuid(), City: null, CountryCode: null, Latitude: null, Longitude: null, PlaceId: null,
        Bio: null, Pronouns: null, BirthdayDay: null, BirthdayMonth: null, EmergencyContactName: null,
        EmergencyContactPhone: null, EmergencyContactRelationship: null, HasCustomPicture: false,
        ProfilePictureContentType: null, ProfilePictureFileKey: null, CreatedAt: default, UpdatedAt: default,
        AdminNotes: null, ContributionInterests: null, BoardNotes: null, NoPriorBurnExperience: false,
        ContactFields: [], Languages: [], VolunteerHistory: []);
}
