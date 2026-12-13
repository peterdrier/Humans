using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Development.Services;
using Humans.Users.Contracts;
using NodaTime;
using NSubstitute;

namespace Humans.Development.Tests;

public class ContactScrubberTests
{
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IContactFieldService _contactFields = Substitute.For<IContactFieldService>();
    private readonly IProfileEditorService _profileEditor = Substitute.For<IProfileEditorService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();

    public ContactScrubberTests()
    {
        _contactFields.SaveContactFieldsAsync(default, default!, default, default).ReturnsForAnyArgs(new ProfileEditResult(true));
        _profileEditor.SaveProfileAsync(default, default!, default, default, default, default)
            .ReturnsForAnyArgs(new ProfileEditResult(true));
    }

    [HumansFact]
    public async Task ScrubAsync_RealAccountWithContactFields_BlanksThem()
    {
        var retiredEmail = Field(default);
        var real = Person(profile: UserFixtures.Profile(contactFields: [Field(ContactFieldType.Phone), retiredEmail]));
        Returns(real);

        var said = await Sut().ScrubAsync(Actor);

        await _contactFields.Received(1).SaveContactFieldsAsync(
            real.Id,
            Arg.Is<IReadOnlyList<ContactFieldEditDto>>(f => f.Count == 0),
            Arg.Any<CancellationToken>(),
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Single() == retiredEmail.Id));
        await _audit.Received(1).LogAsync(DevelopmentAuditActions.ContactDetailsScrubbed, AuditSubjectTypes.User,
            real.Id, Arg.Any<string>(), Actor);
        said.Should().Be("Real accounts with contact details blanked: 1.");
    }

    [HumansFact]
    public async Task ScrubAsync_RealAccountWithEmergencyContact_KeepsRestOfProfile()
    {
        var real = Person(profile: UserFixtures.Profile(
            city: "Zaragoza", bio: "Builds things.", birthdayDay: 3, birthdayMonth: 7,
            emergencyContactName: "Someone", emergencyContactPhone: "+34600000000", emergencyContactRelationship: "Sibling"));
        Returns(real);

        await Sut().ScrubAsync(Actor);

        await _profileEditor.Received(1).SaveProfileAsync(
            real.Id,
            Arg.Is<ProfileSaveRequest>(r =>
                r.EmergencyContactName == null && r.EmergencyContactPhone == null && r.EmergencyContactRelationship == null
                && r.BurnerName == "Sparkle" && r.FirstName == "Ana" && r.LastName == "Real"
                && r.City == "Zaragoza" && r.Bio == "Builds things." && r.BirthdayDay == 3 && r.BirthdayMonth == 7
                && r.ProfilePictureData == null && !r.RemoveProfilePicture && r.VolunteerHistory == null),
            Arg.Any<CancellationToken>(),
            Arg.Is<IReadOnlyList<ContactFieldEditDto>>(f => f.Count == 0),
            null,
            Arg.Any<IReadOnlyCollection<Guid>>());
    }

    [HumansFact]
    public async Task ScrubAsync_FakeErasedOrEmptyAccount_IsLeftAlone()
    {
        var withContact = UserFixtures.Profile(contactFields: [Field(ContactFieldType.Phone)], emergencyContactName: "Someone");
        Returns(
            Person(profile: withContact, fake: true),
            Person(profile: withContact, state: UserState.Deleted),
            Person(profile: UserFixtures.Profile()),
            Person(profile: null));

        var said = await Sut().ScrubAsync(Actor);

        await _contactFields.DidNotReceiveWithAnyArgs().SaveContactFieldsAsync(default, default!, default, default);
        await _profileEditor.DidNotReceiveWithAnyArgs().SaveProfileAsync(default, default!, default, default, default, default);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, Guid.Empty);
        said.Should().Be("Real accounts with contact details blanked: 0.");
    }

    [HumansFact]
    public async Task ScrubAsync_SaveRefused_IsCountedNotAudited()
    {
        Returns(Person(profile: UserFixtures.Profile(contactFields: [Field(ContactFieldType.Telegram)])));
        _contactFields.SaveContactFieldsAsync(default, default!, default, default).ReturnsForAnyArgs(new ProfileEditResult(false));

        var said = await Sut().ScrubAsync(Actor);

        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, Guid.Empty);
        said.Should().Be("Real accounts with contact details blanked: 0. Refused: 1, see the logs.");
    }

    private ContactScrubber Sut() => new(_users, _contactFields, _profileEditor, _audit);

    private void Returns(params UserInfo[] people) =>
        _users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(people);

    private static UserInfo Person(ProfileInfo? profile, bool fake = false, UserState state = UserState.Active) =>
        UserInfo.Create(
            new User
            {
                Id = Guid.NewGuid(),
                State = state,
                BurnerName = "Sparkle",
                FirstName = "Ana",
                LastName = "Real",
                MarkedFakeAt = fake ? Instant.FromUtc(2026, 12, 1, 0, 0) : null,
            },
            [], [], profile);

    private static ContactFieldInfo Field(ContactFieldType type) =>
        new(Guid.NewGuid(), type, null, "value", ContactFieldVisibility.AllActiveProfiles, 0);
}
