using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Users.Services;
using NodaTime;

namespace Humans.Users.Tests.Services;

public class HighContrastCalculatorTests
{
    [HumansFact]
    public void Count_WithSuspendedUsers_CountsActiveChoices()
    {
        var snapshot = new List<UserInfo>
        {
            MakeUserInfo(highContrast: true),
            MakeUserInfo(highContrast: false),
            MakeUserInfo(),
            MakeUserInfo(),
            MakeUserInfo(UserState.Suspended, highContrast: true),
        };

        HighContrastCalculator.Count(snapshot)
            .Should().Be(new HighContrastCount(On: 1, Off: 1, Device: 2));
    }

    private static UserInfo MakeUserInfo(UserState state = UserState.Active, bool? highContrast = null)
    {
        var id = Guid.NewGuid();
        return UserInfoFactory.Create(
            user: new User
            {
                Id = id,
                DisplayName = "U",
                State = state,
                HighContrast = highContrast,
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            },
            userEmails: [],
            externalLogins: [],
            profile: new Profile { UserId = id },
            contactFields: [],
            profileLanguages: [],
            volunteerHistory: []);
    }
}
