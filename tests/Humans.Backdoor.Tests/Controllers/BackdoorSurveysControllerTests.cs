using System.Text.Json;
using AwesomeAssertions;
using Humans.Backdoor.Controllers;
using Humans.Surveys.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using NSubstitute;

namespace Humans.Backdoor.Tests.Controllers;

/// <summary>
/// The query parsing, filtering, paging and formatting the machine survey API does on top of
/// <see cref="ISurveyAnalysisRead"/>.
/// Everything below is controller work: the service is a substitute throughout.
/// </summary>
public class BackdoorSurveysControllerTests
{
    private static readonly Instant Submitted = Instant.FromUtc(2026, 6, 4, 9, 30);

    private readonly ISurveyAnalysisRead _surveys = Substitute.For<ISurveyAnalysisRead>();
    private readonly BackdoorSurveysController _sut;

    private readonly Guid _actor = Guid.NewGuid();

    public BackdoorSurveysControllerTests()
    {
        _sut = new BackdoorSurveysController(_surveys, Substitute.For<IUserService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
                {
                    User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                        [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, _actor.ToString())], "key"))
                }
            }
        };
    }

    private static SurveyExportQuestion Choice(Guid id, string prompt, params (string Value, string Label)[] opts) =>
        new(id, prompt, SurveyQuestionType.MultiChoice, [.. opts.Select(o => new SurveyExportOption(o.Value, o.Label))]);

    private static SurveyExportRow Row(
        ResponseAnonymity anon, Instant? at, Guid? userId, string? userName, params SurveyExportAnswer[] answers) =>
        new(Guid.NewGuid(), anon, SurveyInputMethod.UserSpecificLink, "en", at, userId, userName, answers);

    private static List<object> Items(IActionResult result)
    {
        var value = result.Should().BeOfType<OkObjectResult>().Subject.Value!;
        return [.. (IEnumerable<object>)value.GetType().GetProperty("items")!.GetValue(value)!];
    }

    [HumansFact]
    public async Task Definition_MissingSurvey_IsNotFound()
    {
        var id = Guid.NewGuid();
        _surveys.GetDefinitionAsync(id, Arg.Any<CancellationToken>()).Returns((SurveyDefinitionSnapshot?)null);

        var result = await _sut.Definition(id, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Definition_Enums_SerialiseAsStrings()
    {
        var id = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        _surveys.GetDefinitionAsync(id, Arg.Any<CancellationToken>()).Returns(new SurveyDefinitionSnapshot(
            id, "My Survey", SurveyStatus.Open, "en",
            [
                new SurveyDefinitionQuestion(
                    questionId, 1, 0, SurveyQuestionType.Grid, "Availability", null, true, null, null,
                    ShowIf: null,
                    GridSelectionMode: GridSelectionMode.Single,
                    GridRows: [new SurveyExportGridRow("monday", "Monday")],
                    Images: [],
                    Options: [new SurveyExportOption("morning", "Morning")]),
            ]));

        var result = await _sut.Definition(id, Xunit.TestContext.Current.CancellationToken);

        var json = JsonSerializer.Serialize(result.Should().BeOfType<OkObjectResult>().Subject.Value);
        json.Should().Contain(@"""title"":""My Survey""");
        json.Should().Contain(@"""status"":""Open""");
        json.Should().Contain(@"""type"":""Grid""");
        json.Should().Contain(@"""gridSelectionMode"":""Single""");
        json.Should().Contain(@"""value"":""monday""");
        json.Should().Contain(@"""label"":""Morning""");
    }

    [HumansFact]
    public async Task Definition_ChoiceComment_CarriesTriggerMetadata()
    {
        var id = Guid.NewGuid();
        _surveys.GetDefinitionAsync(id, Arg.Any<CancellationToken>()).Returns(new SurveyDefinitionSnapshot(
            id, "My Survey", SurveyStatus.Open, "en",
            [
                new SurveyDefinitionQuestion(
                    Guid.NewGuid(), 1, 0, SurveyQuestionType.SingleChoice, "Pick", null,
                    false, null, null, null, null, [], [],
                    [new SurveyExportOption("other", "Other")],
                    Comment: new SurveyDefinitionComment("Please explain", ["other"])),
            ]));

        var result = await _sut.Definition(id, Xunit.TestContext.Current.CancellationToken);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            result.Should().BeOfType<OkObjectResult>().Subject.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var comment = json.RootElement.GetProperty("questions")[0].GetProperty("comment");
        comment.GetProperty("prompt").GetString().Should().Be("Please explain");
        comment.GetProperty("optionValues").EnumerateArray().Select(value => value.GetString())
            .Should().Equal("other");
    }

    [HumansFact]
    public async Task Definition_RankedChoice_CarriesBallotSettings()
    {
        var id = Guid.NewGuid();
        _surveys.GetDefinitionAsync(id, Arg.Any<CancellationToken>()).Returns(new SurveyDefinitionSnapshot(
            id, "My Survey", SurveyStatus.Open, "en",
            [
                new SurveyDefinitionQuestion(
                    Guid.NewGuid(), 1, 0, SurveyQuestionType.RankedChoice, "Rank", null,
                    false, null, null, null, null, [], [],
                    [new SurveyExportOption("a", "Apple"), new SurveyExportOption("b", "Banana")],
                    RankedSettings: new SurveyRankedSettings(true, false, "RankedPairs"),
                    RankedUnavailableOptionValues: ["b"]),
            ]));

        var result = await _sut.Definition(id, Xunit.TestContext.Current.CancellationToken);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            result.Should().BeOfType<OkObjectResult>().Subject.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var question = json.RootElement.GetProperty("questions")[0];
        var settings = question.GetProperty("rankedSettings");
        settings.GetProperty("allowEqualRanks").GetBoolean().Should().BeTrue();
        settings.GetProperty("allowReject").GetBoolean().Should().BeFalse();
        settings.GetProperty("officialMethod").GetString().Should().Be("RankedPairs");
        question.GetProperty("rankedUnavailableOptionValues").EnumerateArray().Select(value => value.GetString())
            .Should().Equal("b");
    }

    [HumansFact]
    public async Task Definition_InformationBlock_CarriesMarkdownWithImages()
    {
        var id = Guid.NewGuid();
        _surveys.GetDefinitionAsync(id, Arg.Any<CancellationToken>()).Returns(new SurveyDefinitionSnapshot(
            id, "My Survey", SurveyStatus.Open, "en",
            [
                new SurveyDefinitionQuestion(
                    Guid.NewGuid(), 1, 0, SurveyQuestionType.Information, "Forecast", "**Read this first**",
                    false, null, null, null, null, GridRows: [],
                    Images: [new SurveyDefinitionImage(Guid.NewGuid(), "/uploads/surveys/fire.png", "Fire risk", "Fire risk table")],
                    Options: []),
            ]));

        var result = await _sut.Definition(id, Xunit.TestContext.Current.CancellationToken);

        var json = JsonSerializer.Serialize(result.Should().BeOfType<OkObjectResult>().Subject.Value);
        json.Should().Contain(@"""type"":""Information""");
        json.Should().Contain(@"""markdown"":""**Read this first**""");
        json.Should().Contain(@"""url"":""/uploads/surveys/fire.png""");
        json.Should().Contain(@"""altText"":""Fire risk table""");
    }

    [HumansFact]
    public async Task Responses_MissingSurvey_IsNotFound()
    {
        var id = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((SurveyResponseExport?)null);

        var result = await _sut.Responses(id, null, null, 100, null, null, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<NotFoundResult>();
        await _surveys.Received(1).GetResponseExportAsync(id, _actor, Xunit.TestContext.Current.CancellationToken);
    }

    [HumansFact]
    public async Task Responses_AnonymityFilter_IsApplied()
    {
        var id = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en", [],
            [
                Row(ResponseAnonymity.Identified, Submitted, Guid.NewGuid(), "Sparkle"),
                Row(ResponseAnonymity.Anonymous, Submitted, null, null),
            ]));

        var result = await _sut.Responses(
            id, ResponseAnonymity.Anonymous, null, 100, null, null, Xunit.TestContext.Current.CancellationToken);

        var items = Items(result);
        items.Should().HaveCount(1);
        items[0].GetType().GetProperty("anonymity")!.GetValue(items[0]).Should().Be("Anonymous");
    }

    [HumansFact]
    public async Task Responses_ExportIdentityColumns_AreCarried()
    {
        var id = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en", [],
            [
                Row(ResponseAnonymity.Identified, Submitted, userId, "Sparkle"),
                Row(ResponseAnonymity.Anonymous, Submitted, null, null),
            ]));

        var items = Items(await _sut.Responses(id, null, null, 100, null, null, Xunit.TestContext.Current.CancellationToken));

        items[0].GetType().GetProperty("userName")!.GetValue(items[0]).Should().Be("Sparkle");
        items[1].GetType().GetProperty("userId")!.GetValue(items[1]).Should().BeNull();
        items[1].GetType().GetProperty("userName")!.GetValue(items[1]).Should().BeNull();
    }

    [HumansFact]
    public async Task Responses_SinceFilter_IsApplied()
    {
        var id = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en", [],
            [
                Row(ResponseAnonymity.Anonymous, Instant.FromUtc(2026, 1, 1, 0, 0), null, null),
                Row(ResponseAnonymity.Anonymous, Submitted, null, null),
            ]));

        var result = await _sut.Responses(
            id, null, "2026-03-01T00:00:00Z", 100, null, null, Xunit.TestContext.Current.CancellationToken);

        Items(result).Should().HaveCount(1);   // only the June row survives the March cutoff
    }

    [HumansFact]
    public async Task Responses_MalformedSince_IsRejected()
    {
        var id = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new SurveyResponseExport(id, "T", "en", [], []));

        var result = await _sut.Responses(id, null, "not-a-date", 100, null, null, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [HumansFact]
    public async Task Responses_Cursor_PagesResults()
    {
        var id = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en", [],
            [.. Enumerable.Range(0, 3).Select(_ => Row(ResponseAnonymity.Anonymous, Submitted, null, null))]));

        var first = await _sut.Responses(
            id, null, null, limit: 2, cursor: null, format: null, Xunit.TestContext.Current.CancellationToken);
        Items(first).Should().HaveCount(2);
        var firstValue = ((OkObjectResult)first).Value!;
        var nextCursor = (string?)firstValue.GetType().GetProperty("nextCursor")!.GetValue(firstValue);
        nextCursor.Should().NotBeNull();

        var second = await _sut.Responses(
            id, null, null, limit: 2, cursor: nextCursor, format: null, Xunit.TestContext.Current.CancellationToken);
        Items(second).Should().HaveCount(1);
        var secondValue = ((OkObjectResult)second).Value!;
        ((string?)secondValue.GetType().GetProperty("nextCursor")!.GetValue(secondValue)).Should().BeNull();
    }

    [HumansFact]
    public async Task Responses_MarkdownFormat_ReturnsMarkdown()
    {
        var id = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en",
            [Choice(questionId, "Pick", ("a", "Apple"), ("b", "Banana"))],
            [Row(ResponseAnonymity.Anonymous, Submitted, null, null,
                new SurveyExportAnswer(questionId, ["a", "b"], ["Apple", "Banana"], null, null))]));

        var result = await _sut.Responses(id, null, null, 100, null, "md", Xunit.TestContext.Current.CancellationToken);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.ContentType.Should().StartWith("text/markdown");
        content.Content.Should().Contain("| Pick |");
        content.Content.Should().Contain("a\\|b");   // pipe escaped for the MD table
    }

    [HumansFact]
    public async Task Responses_GridSelections_AreResolved()
    {
        var id = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        _surveys.GetResponseExportAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new SurveyResponseExport(
            id, "T", "en",
            [
                new SurveyExportQuestion(
                    questionId, "Availability", SurveyQuestionType.Grid,
                    [new SurveyExportOption("morning", "Morning")],
                    GridSelectionMode.Single,
                    [new SurveyExportGridRow("monday", "Monday")]),
            ],
            [
                Row(ResponseAnonymity.Anonymous, Submitted, null, null,
                    new SurveyExportAnswer(
                        questionId, [], [], null, null,
                        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["monday"] = ["morning"] },
                        [new ResolvedGridSelection("monday", "Monday", ["morning"], ["Morning"])])),
            ]));

        var result = await _sut.Responses(id, null, null, 100, null, null, Xunit.TestContext.Current.CancellationToken);

        var json = JsonSerializer.Serialize(result.Should().BeOfType<OkObjectResult>().Subject.Value);
        json.Should().Contain(@"""gridSelections"":{""monday"":[""morning""]}");
        json.Should().Contain(@"""rowValue"":""monday""");
        json.Should().Contain(@"""columnLabels"":[""Morning""]");
    }

    [HumansFact]
    public async Task Aggregates_MissingSurvey_IsNotFound()
    {
        var id = Guid.NewGuid();
        _surveys.GetResultsAsync(id, Arg.Any<CancellationToken>()).Returns((SurveyResultsView?)null);

        var result = await _sut.Aggregates(id, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Aggregates_ExistingSurvey_ProjectsFunnel()
    {
        var id = Guid.NewGuid();
        _surveys.GetResultsAsync(id, Arg.Any<CancellationToken>()).Returns(new SurveyResultsView(
            id, "T", SurveyStatus.Closed, 10, 4, 0.4,
            new SurveyFunnel(LinkStarted: 6, LinkFinished: 3, SlugStarted: 2, SlugFinished: 1),
            [
                new QuestionAggregate(Guid.NewGuid(), "Later page", SurveyQuestionType.ShortText, [], [], null, []) { PageNumber = 2, Order = 0 },
                new QuestionAggregate(Guid.NewGuid(), "Later question", SurveyQuestionType.ShortText, [], [], null, []) { PageNumber = 1, Order = 2 },
                new QuestionAggregate(Guid.NewGuid(), "First", SurveyQuestionType.SingleChoice, [
                    new OptionCount("maybe", "Maybe", 0, 0) { Order = 3 },
                    new OptionCount("yes", "Yes", 3, 75) { Order = 1 },
                    new OptionCount("no", "No", 1, 25) { Order = 2 },
                ], [], null, []) { PageNumber = 1, Order = 1 },
            ], []));

        var result = await _sut.Aggregates(id, Xunit.TestContext.Current.CancellationToken);

        var value = result.Should().BeOfType<OkObjectResult>().Subject.Value!;
        value.GetType().GetProperty("status")!.GetValue(value).Should().Be("Closed");
        value.GetType().GetProperty("responseRate")!.GetValue(value).Should().Be(0.4);
        var funnel = value.GetType().GetProperty("funnel")!.GetValue(value)!;
        funnel.GetType().GetProperty("linkStarted")!.GetValue(funnel).Should().Be(6);
        funnel.GetType().GetProperty("slugFinished")!.GetValue(funnel).Should().Be(1);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value));
        var questions = json.RootElement.GetProperty("questions").EnumerateArray().ToList();
        questions.Select(question => question.GetProperty("prompt").GetString())
            .Should().Equal("First", "Later question", "Later page");
        var options = questions[0].GetProperty("optionCounts").EnumerateArray().ToList();
        options.Select(option => option.GetProperty("value").GetString()).Should().Equal("yes", "no", "maybe");
        options.SelectMany(option => option.EnumerateObject()).Select(property => property.Name).Should().NotContain("order");
        questions.SelectMany(question => question.EnumerateObject()).Select(property => property.Name)
            .Should().NotContain(new[] { "pageNumber", "order" });
    }
}
