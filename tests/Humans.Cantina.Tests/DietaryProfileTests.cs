using Humans.Base.Interfaces;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base;
using Humans.Cantina.Contracts;
using Humans.Cantina.Data;
using Humans.Cantina.Domain;
using Humans.Cantina.Services;
using Humans.Shifts.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Cantina.Tests;

/// <summary>Dietary reads, saves, opt-out, merge, export, erasure and the dashboard nudge.</summary>
public class DietaryProfileTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 21, 12, 0);

    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IDietaryProfileRepository _repo;
    private readonly DietaryProfileService _sut;

    public DietaryProfileTests()
    {
        var options = TestDbOptions.InMemory<CantinaDbContext>();
        _repo = new DietaryProfileRepository(new TestDbContextFactory<CantinaDbContext>(options));
        _sut = new DietaryProfileService(_repo, _users, new FakeClock(Now));
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));
    }

    private UserInfo SeedUser(Guid id, Guid? resolvesTo = null)
    {
        var info = UserInfo.Create(
            new User { Id = resolvesTo ?? id, BurnerName = "Ana", CreatedAt = Now },
            [], [], UserFixtures.Profile());
        _users.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(info);
        return info;
    }

    private static DietaryProfileInfo Answers(Guid id, string? preference = "Vegan",
        IReadOnlyList<string>? allergies = null, string? allergyOther = null,
        IReadOnlyList<string>? intolerances = null, string? intoleranceOther = null) =>
        new(id, preference, allergies ?? [], allergyOther, intolerances ?? [], intoleranceOther);

    [HumansTheory]
    [Xunit.InlineData("missing", false)]
    [Xunit.InlineData("missing", true)]
    [Xunit.InlineData("deleted", false)]
    [Xunit.InlineData("deleted", true)]
    [Xunit.InlineData("legacy", false)]
    [Xunit.InlineData("legacy", true)]
    public async Task Write_UnavailableAccount_DoesNotCreateProfile(string kind, bool decline)
    {
        var id = Guid.NewGuid();
        if (!string.Equals(kind, "missing", StringComparison.Ordinal))
        {
            var person = SeedUser(id);
            await _sut.SaveAsync(id, Answers(id));
            await _sut.EraseForUserAsync(id, CancellationToken.None);
            person = string.Equals(kind, "legacy", StringComparison.Ordinal)
                ? person with { IdentityEmailColumn = "erased@gdpr.local" }
                : person with { State = UserState.Deleted };
            _users.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(person);
        }

        if (decline) (await _sut.DeclineAsync(id)).Should().Be("Cantina_Dietary_SaveFailed");
        else (await _sut.SaveAsync(id, Answers(id))).Should().Be("Cantina_Dietary_SaveFailed");

        (await _repo.GetAsync(id)).Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Write_ArchivedId_UpdatesSurvivor(bool decline)
    {
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        SeedUser(archived, resolvesTo: survivor);
        SeedUser(survivor);
        await _sut.SaveAsync(survivor, Answers(survivor));

        if (decline) (await _sut.DeclineAsync(archived)).Should().BeNull();
        else (await _sut.SaveAsync(archived, Answers(archived, "Vegetarian"))).Should().BeNull();

        (await _repo.GetAsync(archived)).Should().BeNull();
        var saved = (await _sut.GetDietaryProfileAsync(archived))!;
        saved.UserId.Should().Be(survivor);
        saved.DeclinedToAnswer.Should().Be(decline);
        saved.DietaryPreference.Should().Be(decline ? null : "Vegetarian");
    }

    [HumansFact]
    public async Task Read_ReturnsNullUntilAnswersAreSaved()
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        (await _sut.GetDietaryProfileAsync(id)).Should().BeNull();

        (await _sut.SaveAsync(id, Answers(id))).Should().BeNull();
        var saved = await _sut.GetDietaryProfileAsync(id);
        saved!.DietaryPreference.Should().Be("Vegan");
        saved.Allergies.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Read_NoRow_IsNull()
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        (await _sut.GetDietaryProfileAsync(id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Save_ClearingThePreference_RecordsAnUnansweredProfile()
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        await _sut.SaveAsync(id, Answers(id, preference: "  "));

        var read = await _sut.GetDietaryProfileAsync(id);
        read!.DietaryPreference.Should().BeNull();
        read.HasPreference.Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData("preference", "Cantina_Dietary_PreferenceTooLong")]
    [Xunit.InlineData("allergy", "Cantina_Dietary_OtherTextTooLong")]
    [Xunit.InlineData("intolerance", "Cantina_Dietary_OtherTextTooLong")]
    public async Task Save_OverlongStoredText_RefusesWithoutReplacingOptOut(string field, string expectedError)
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        await _sut.DeclineAsync(id);
        var before = await _sut.GetDietaryProfileAsync(id);
        var answers = field switch
        {
            "preference" => Answers(id, preference: new string('x', 201)),
            "allergy" => Answers(id, allergies: [DietaryOptions.OtherOption], allergyOther: new string('x', 501)),
            _ => Answers(id, intolerances: [DietaryOptions.OtherOption], intoleranceOther: new string('x', 501))
        };

        var error = await _sut.SaveAsync(id, answers);

        error.Should().Be(expectedError);
        (await _sut.GetDietaryProfileAsync(id)).Should().BeEquivalentTo(before);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Save_AtStorageBounds_KeepsUnicode(bool supplementaryCharacters)
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        var character = supplementaryCharacters ? "🌱" : "x";
        var preference = string.Concat(Enumerable.Repeat(character, 200));
        var other = string.Concat(Enumerable.Repeat(character, 500));

        var error = await _sut.SaveAsync(id, Answers(id, preference,
            [DietaryOptions.OtherOption], "  " + other + "  ",
            [DietaryOptions.OtherOption], "  " + other + "  "));

        error.Should().BeNull();
        var saved = await _sut.GetDietaryProfileAsync(id);
        saved!.DietaryPreference.Should().Be(preference);
        saved.AllergyOtherText.Should().Be(other);
        saved.IntoleranceOtherText.Should().Be(other);
    }

    [HumansFact]
    public async Task Save_LengthGuards_IgnoreDiscardedText()
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        var error = await _sut.SaveAsync(id, Answers(id, preference: new string(' ', 201),
            allergyOther: new string('x', 501), intoleranceOther: new string('x', 501)));

        error.Should().BeNull();
        var saved = await _sut.GetDietaryProfileAsync(id);
        saved!.DietaryPreference.Should().BeNull();
        saved.AllergyOtherText.Should().BeNull();
        saved.IntoleranceOtherText.Should().BeNull();
    }

    [HumansFact]
    public async Task Save_UnknownChips_AreDropped()
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        await _sut.SaveAsync(id, Answers(id,
            allergies: ["Peanut", "Kryptonite", "Peanut"], allergyOther: "ignored",
            intolerances: ["Other"], intoleranceOther: "  Fructose  "));

        var read = await _sut.GetDietaryProfileAsync(id);
        read!.Allergies.Should().Equal("Peanut");
        read.AllergyOtherText.Should().BeNull();
        read.Intolerances.Should().Equal(DietaryOptions.OtherOption);
        read.IntoleranceOtherText.Should().Be("Fructose");
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Save_OtherWithoutText_IsRefused(bool allergy)
    {
        var id = Guid.NewGuid();
        SeedUser(id);

        var error = await _sut.SaveAsync(id, allergy
            ? Answers(id, allergies: ["Other"], allergyOther: " ")
            : Answers(id, intolerances: ["Other"]));

        error.Should().Be(allergy ? "Cantina_Dietary_AllergyOther_Required" : "Cantina_Dietary_IntoleranceOther_Required");
        (await _repo.GetAsync(id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Read_WithAMergedAwayId_ReadsTheSurvivorsRow()
    {
        var survivor = Guid.NewGuid();
        var archived = Guid.NewGuid();
        SeedUser(survivor);
        SeedUser(archived, resolvesTo: survivor);
        await _sut.SaveAsync(survivor, Answers(survivor, preference: "Pescatarian"));

        (await _sut.GetDietaryProfileAsync(archived))!.DietaryPreference.Should().Be("Pescatarian");
    }

    [HumansFact]
    public async Task BulkRead_MergedIds_AreResolved()
    {
        var withRow = Guid.NewGuid();
        var archived = Guid.NewGuid();
        var nothing = Guid.NewGuid();
        var infos = new Dictionary<Guid, UserInfo>
        {
            [withRow] = SeedUser(withRow),
            [archived] = SeedUser(archived, resolvesTo: withRow),
            [nothing] = SeedUser(nothing),
        };
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(infos));
        await _sut.SaveAsync(withRow, Answers(withRow));

        var read = await _sut.GetDietaryProfilesAsync([withRow, archived, nothing]);

        read.Keys.Should().BeEquivalentTo([withRow, archived]);
        read[withRow].DietaryPreference.Should().Be("Vegan");
        read[archived].DietaryPreference.Should().Be("Vegan");
    }

    [HumansFact]
    public async Task Decline_ReadBack_IsOptOut()
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        (await _sut.GetDietaryProfileAsync(id)).Should().BeNull();

        await _sut.DeclineAsync(id);

        var read = await _sut.GetDietaryProfileAsync(id);
        read!.DeclinedToAnswer.Should().BeTrue();
        read.HasPreference.Should().BeFalse();
    }

    [HumansFact]
    public async Task Decline_ExistingAnswers_AreCleared()
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        await _sut.SaveAsync(id, Answers(id, allergies: ["Egg"], intolerances: ["Other"], intoleranceOther: "Fructose"));

        await _sut.DeclineAsync(id);

        var declined = await _repo.GetAsync(id);
        declined!.DeclinedToAnswer.Should().BeTrue();
        declined.DietaryPreference.Should().BeNull();
        declined.Allergies.Should().BeEmpty();
        declined.Intolerances.Should().BeEmpty();
        declined.IntoleranceOtherText.Should().BeNull();

        await _sut.SaveAsync(id, Answers(id, preference: "Vegetarian"));

        var answered = await _sut.GetDietaryProfileAsync(id);
        answered!.DeclinedToAnswer.Should().BeFalse();
        answered.DietaryPreference.Should().Be("Vegetarian");
    }

    [HumansFact]
    public async Task Merge_SurvivorHasNoAnswers_MovesSourceRow()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        SeedUser(from);
        SeedUser(to);
        await _sut.SaveAsync(from, Answers(from, preference: "Vegetarian"));

        await _sut.ReassignAsync(from, to, Guid.NewGuid(), Now, CancellationToken.None);

        (await _repo.GetAsync(from)).Should().BeNull();
        (await _repo.GetAsync(to))!.DietaryPreference.Should().Be("Vegetarian");
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, true)]
    public async Task Merge_SurvivorDeclined_KeepsDecline(bool survivorHasRow, bool declined)
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        SeedUser(source);
        SeedUser(target);
        await _sut.SaveAsync(source, Answers(source));
        var answeredId = survivorHasRow ? target : source;
        if (declined) await _sut.DeclineAsync(answeredId);
        else await _sut.SaveAsync(answeredId, Answers(answeredId, preference: null));

        await _sut.ReassignAsync(source, target, Guid.NewGuid(), Now, CancellationToken.None);
        await _sut.ReassignAsync(source, target, Guid.NewGuid(), Now, CancellationToken.None);

        var expected = Answers(target, preference: null) with { DeclinedToAnswer = declined };
        (await _sut.GetDietaryProfileAsync(target)).Should().BeEquivalentTo(expected);
        (await _repo.GetAsync(source)).Should().BeNull();
    }

    [HumansFact]
    public async Task Merge_TheSurvivorsSavedAnswersWin()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        SeedUser(from);
        SeedUser(to);
        await _sut.SaveAsync(to, Answers(to, preference: "Omnivore"));
        await _sut.SaveAsync(from, Answers(from, preference: "Vegetarian"));

        await _sut.ReassignAsync(from, to, Guid.NewGuid(), Now, CancellationToken.None);

        (await _repo.GetAsync(from)).Should().BeNull();
        (await _repo.GetAsync(to))!.DietaryPreference.Should().Be("Omnivore");
    }

    [HumansFact]
    public async Task Export_FoodAnswers_AreIncluded()
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        await _sut.SaveAsync(id, Answers(id, allergies: ["Egg"]));

        var slice = (await _sut.ContributeForUserAsync(id, CancellationToken.None)).Single();
        slice.SectionName.Should().Be(DietaryProfileService.DietaryProfileSlice);
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.Should().Contain("Vegan").And.Contain("Egg")
            .And.Contain("\"DeclinedToAnswer\":false");
        _sut.ErasureDeclaration.Should().ContainKey(DietaryProfileService.DietaryProfileSlice);

        await _sut.EraseForUserAsync(id, CancellationToken.None);

        (await _repo.GetAsync(id)).Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData(false, "Todo_DietaryMedical_NoShift_Pending")]
    [Xunit.InlineData(true, "Todo_DietaryMedical_Pending")]
    public async Task Nudge_ShowsWhileNoPreference_CopyFollowsTheQualifyingSignup(bool qualifying, string copy)
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        var shifts = Substitute.For<IShiftService>();
        shifts.HasQualifyingCantinaSignupAsync(id, Arg.Any<CancellationToken>()).Returns(qualifying);

        var entries = await ((ISectionThingsToDo)new Section()).EntriesAsync(NudgeServices(shifts), Principal(id));

        var entry = entries.Should().ContainSingle().Subject;
        entry.Key.Should().Be("dietary");
        entry.Controller.Should().Be("CantinaProfile");
        entry.Action.Should().Be("Dietary");
        entry.Description.Should().Be(copy);
    }

    [HumansFact]
    public async Task Nudge_IsGoneOnceAPreferenceIsOnFile()
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        await _sut.SaveAsync(id, Answers(id));

        var entries = await ((ISectionThingsToDo)new Section()).EntriesAsync(
            NudgeServices(Substitute.For<IShiftService>()), Principal(id));

        entries.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Nudge_IsGoneAfterTheOptOut()
    {
        var id = Guid.NewGuid();
        SeedUser(id);
        await _sut.DeclineAsync(id);

        var entries = await ((ISectionThingsToDo)new Section()).EntriesAsync(
            NudgeServices(Substitute.For<IShiftService>()), Principal(id));

        entries.Should().BeEmpty();
    }

    private IServiceProvider NudgeServices(IShiftService shifts)
    {
        var localizer = Substitute.For<IStringLocalizer<SharedResource>>();
        localizer[Arg.Any<string>()].Returns(ci => new LocalizedString(ci.Arg<string>(), ci.Arg<string>()));
        return new ServiceCollection()
            .AddSingleton<ICantinaService>(_sut)
            .AddSingleton(shifts)
            .AddSingleton(localizer)
            .BuildServiceProvider();
    }

    private static ClaimsPrincipal Principal(Guid userId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
}
