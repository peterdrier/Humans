using AwesomeAssertions;
using Humans.Surveys.Contracts;
using Humans.Surveys.Domain;
using Humans.Surveys.Services;
using Humans.Surveys.Services.WordingCheck;

namespace Humans.Surveys.Tests.Services;

public class WordingCheckParserTests
{
    private static readonly Guid IntroId = Guid.NewGuid();
    private static readonly Guid ColourId = Guid.NewGuid();
    private static readonly Guid WhyId = Guid.NewGuid();

    private static LocalizedText L(string en) => new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = en });

    private static QuestionInput Question(Guid id, int order, SurveyQuestionType type, string prompt,
        BranchCondition? showIf = null, params OptionInput[] options) =>
        new(id, 1, order, type, L(prompt), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, showIf, options);

    /// <summary>Item 1 is information, 2 a choice, 3 shows only when 2 is "red".</summary>
    private static SurveyEditInput Survey() => new(
        L("Team survey"), L("Tell us"), L("Thanks"), LocalizedText.Empty, LocalizedText.Empty,
        "en", false, null, null, null, null, null, null,
        [
            Question(IntroId, 0, SurveyQuestionType.Information, "About this survey") with { HelpText = L("Two minutes.") },
            Question(ColourId, 1, SurveyQuestionType.SingleChoice, "Which colour?", null,
                new OptionInput(Guid.NewGuid(), 0, "red", L("Red")),
                new OptionInput(Guid.NewGuid(), 1, "blue", L("Blue"))),
            Question(WhyId, 2, SurveyQuestionType.LongText, "Why red?", new BranchCondition
            {
                Clauses = [new BranchClause { QuestionId = ColourId, Operator = BranchOperator.Is, OptionValues = ["red"] }],
            }),
        ]);

    private static QuestionRewrite Choice(params string[] options) =>
        new(SurveyQuestionType.SingleChoice, "Which colour do you like most?", null, false, options, null, null, null, null);

    [HumansFact]
    public void Parse_UnknownFindingCode_DropsFinding()
    {
        const string json = """
            {"questions":[{"number":2,"hears":"Pick one.","offPurpose":null,"rewrite":null,
              "findings":[{"code":"leading","why":"Signals."},{"code":"made_up","why":"No."}]}]}
            """;

        var result = WordingCheckParser.Parse(json, Survey());

        result.Questions.Single(q => q.QuestionId == ColourId).Findings
            .Should().ContainSingle().Which.Kind.Should().Be(WordingFinding.Leading);
    }

    [HumansFact]
    public void Parse_SkippedQuestion_ReportsPartialCoverage()
    {
        const string json = """
            {"questions":[{"number":3,"hears":"Why?","findings":[]},
                          {"number":3,"hears":"Duplicate"},{"number":1,"hears":"Information"},
                          {"number":99,"hears":"Unknown"}]}
            """;

        var result = WordingCheckParser.Parse(json, Survey());

        result.Questions.Should().HaveCount(2);
        result.Readings.Should().Be(1);
        result.Questions.Single(q => q.Number == 3).Hears.Should().Be("Why?");
    }

    [HumansFact]
    public void Parse_BlankReading_PreservesFindings()
    {
        const string json = """
            {"questions":[{"number":2,"hears":"  ","offPurpose":"Check the topic."}]}
            """;

        var result = WordingCheckParser.Parse(json, Survey());

        result.Readings.Should().Be(0);
        result.Questions.Single(q => q.Number == 2).OffPurpose.Should().Be("Check the topic.");
    }

    [HumansFact]
    public void Parse_AllQuestionsRead_ReportsCompleteCoverage()
    {
        const string json = """
            {"questions":[{"number":2,"hears":"Choose."},{"number":3,"hears":"Explain."}]}
            """;

        var result = WordingCheckParser.Parse(json, Survey());

        result.Readings.Should().Be(2);
    }

    [HumansFact]
    public void Parse_InformationItem_KeepsNumbering()
    {
        const string json = """{"questions":[{"number":3,"hears":"Why I chose red.","findings":[]}]}""";

        var result = WordingCheckParser.Parse(json, Survey());

        result.Questions.Select(q => (q.QuestionId, q.Number)).Should().Equal((ColourId, 2), (WhyId, 3));
        result.Questions.Single(q => q.QuestionId == WhyId).Hears.Should().Be("Why I chose red.");
    }

    [HumansFact]
    public void Parse_NotJson_ReturnsUnreadable()
    {
        var result = WordingCheckParser.Parse("Sorry, I cannot", Survey());

        result.Failure.Should().Be(WordingCheckFailure.Unreadable);
    }

    [HumansFact]
    public void Parse_RewriteThatDoesNotSave_DropsRewrite()
    {
        const string json = """
            {"questions":[{"number":2,"hears":"x","findings":[],
              "rewrite":{"type":"rating","prompt":"How much?","helpText":null,"required":true,"options":[],
                         "ratingMin":null,"ratingMax":null,"ratingMinLabel":null,"ratingMaxLabel":null}}]}
            """;

        var result = WordingCheckParser.Parse(json, Survey());

        result.Questions.Single(q => q.QuestionId == ColourId).Rewrite.Should().BeNull();
    }

    [HumansFact]
    public void Parse_TitleRewriteSameAsTitle_DropsRewrite()
    {
        const string json = """{"title":{"findings":[],"rewrite":"Team survey"},"questions":[]}""";

        var result = WordingCheckParser.Parse(json, Survey());

        result.Title!.Rewrite.Should().BeNull();
    }

    [HumansFact]
    public void ApplyRewrite_SameLabel_KeepsOptionValue()
    {
        var changed = WordingCheckParser.ApplyRewrite(Survey(), ColourId, Choice("red", "Green"))!;

        var options = changed.Questions.Single(q => q.Id == ColourId).Options;
        options[0].Value.Should().Be("red");
        options[1].Value.Should().NotBe("blue");
    }

    [HumansFact]
    public void Fits_RewriteDropsShowIfOption_ReturnsFalse()
    {
        WordingCheckParser.Fits(Survey(), ColourId, Choice("Blue", "Green")).Should().BeFalse();
        WordingCheckParser.Fits(Survey(), ColourId, Choice("Red", "Green")).Should().BeTrue();
    }
}
