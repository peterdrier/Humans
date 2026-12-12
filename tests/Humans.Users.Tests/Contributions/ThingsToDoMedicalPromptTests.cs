using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Users.Services;
using Humans.Audit.Contracts;
using Humans.Users.Data.Repositories;
using AwesomeAssertions;
using Humans.Base;
using Humans.Cantina.Contracts;
using Humans.Shifts.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Users.Tests.Contributions;

public class ThingsToDoMedicalPromptTests
{
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IUserRepository _repo = Substitute.For<IUserRepository>();
    private readonly ICantinaService _cantina = Substitute.For<ICantinaService>();
    private readonly IShiftView _shiftView = Substitute.For<IShiftView>();
    private readonly IStringLocalizer<SharedResource> _localizer = Substitute.For<IStringLocalizer<SharedResource>>().AddFormatting();
    private readonly IServiceProvider _services;
    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISectionThingsToDo _sut = new Section();

    public ThingsToDoMedicalPromptTests()
    {
        // Each [key] returns a LocalizedString whose Value == key.
        _localizer[Arg.Any<string>()].Returns(ci => new LocalizedString(ci.Arg<string>(), ci.Arg<string>()));

        _services = new ServiceCollection()
            .AddSingleton(_userService)
            .AddSingleton<ICurrentUserContext>(_caller)
            .AddSingleton(new MedicalConditionsService(_repo, _userService, Substitute.For<IAuditLogService>(), TestUsersCaller.Create(new FakeCurrentUserContext())))
            .AddSingleton(_cantina)
            .AddSingleton(_shiftView)
            .AddSingleton(_localizer)
            .AddSingleton<ILogger<Section>>(NullLogger<Section>.Instance)
            .BuildServiceProvider();
    }

    [HumansFact]
    public async Task MedicalPrompt_DietaryNudgeOpen_IsShown()
    {
        var userId = StubUser(dietary: null, medical: null);

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        var medical = entries.Should().ContainSingle(e => e.Key == "medical").Subject;
        medical.Controller.Should().Be("Profile");
        medical.Action.Should().Be("Medical");
        medical.Description.Should().Be("Todo_Medical_Pending");
    }

    [HumansFact]
    public async Task MedicalPrompt_FoodQuestionAnswered_IsHidden()
    {
        var userId = StubUser(dietary: "Vegan", medical: null);

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        entries.Should().NotContain(e => e.Key == "medical", "members with nothing to declare are never nagged");
    }

    [HumansFact]
    public async Task MedicalPrompt_DeclinedToAnswer_IsHidden()
    {
        var userId = StubUser(dietary: null, medical: null, declined: true);

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        entries.Should().NotContain(e => e.Key == "medical", "the opt-out closes the dietary nudge it rides with");
    }

    [HumansFact]
    public async Task MedicalPrompt_ConditionsOnFile_IsHidden()
    {
        var userId = StubUser(dietary: null, medical: "Epilepsy");

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        entries.Should().NotContain(e => e.Key == "medical");
    }

    [HumansFact]
    public async Task ThingsToDo_PendingReview_HasNoReviewEntry()
    {
        var userId = StubUser(dietary: null, medical: null);

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        entries.Should().NotContain(e => e.Key == "consent-check");
    }

    [HumansFact]
    public async Task ThingsToDo_Users_OmitsDietaryNudge()
    {
        var userId = StubUser(dietary: null, medical: null);

        var entries = await _sut.EntriesAsync(SignedIn(userId));

        entries.Should().NotContain(e => e.Key == "dietary-medical" || e.Key == "dietary");
    }

    private Guid StubUser(string? dietary, string? medical, bool declined = false)
    {
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(UserInfoWith(userId));
        _repo.GetByUserIdReadOnlyAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new Profile { UserId = userId, MedicalConditions = medical });
        _cantina.GetDietaryProfileAsync(userId, Arg.Any<CancellationToken>())
            .Returns(dietary is null && !declined
                ? null
                : new DietaryProfileInfo(userId, dietary, [], null, [], null, declined));
        _shiftView.GetUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<ShiftUserSummary>(new ShiftUserSummary([], [])));
        return userId;
    }

    private IServiceProvider SignedIn(Guid userId)
    {
        _caller.AsUser(userId);
        return _services;
    }

    private static UserInfo UserInfoWith(Guid userId) => UserInfoFactory.Create(
        user: new User { Id = userId, DisplayName = "Test", PreferredLanguage = "en" },
        userEmails: [],
        externalLogins: [],
        profile: new Profile { UserId = userId },
        contactFields: [],
        profileLanguages: [],
        volunteerHistory: []);
}
