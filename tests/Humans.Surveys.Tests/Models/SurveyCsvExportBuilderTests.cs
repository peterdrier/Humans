using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Humans.Surveys.Models;
using NodaTime;
using Humans.Surveys.Contracts;
using Humans.Base.Csv;
using CsvHelper;

namespace Humans.Surveys.Tests.Models;

public sealed class SurveyCsvExportBuilderTests
{
    private static readonly Instant Submitted = Instant.FromUtc(2026, 6, 4, 9, 30);

    [HumansTheory]
    [Xunit.InlineData("response_id")]
    [Xunit.InlineData("anonymity")]
    [Xunit.InlineData("input_method")]
    [Xunit.InlineData("submitted_at")]
    [Xunit.InlineData("user_id")]
    [Xunit.InlineData("user_name")]
    [Xunit.InlineData(" USER_ID ")]
    [Xunit.InlineData("Repeated", "Repeated", "Repeated (aaaaaaaa)")]
    [Xunit.InlineData("=Formula", "'=Formula")]
    public void Build_DuplicateHeaders_GetUniqueNames(params string[] prompts)
    {
        var questions = prompts.Select((prompt, i) => Text(
            Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"aaaaaaaa-0000-0000-0000-{i + 1:000000000000}")), prompt)).ToList();
        var userId = Guid.NewGuid();
        var export = new SurveyResponseExport(Guid.NewGuid(), "T", "en", questions,
            [new SurveyExportRow(Guid.NewGuid(), ResponseAnonymity.Identified, SurveyInputMethod.Slug,
                "en", Submitted, userId, "Sparkle",
                questions.Select((q, i) => new SurveyExportAnswer(q.QuestionId, [], [], $"Answer {i}", null)).ToList())]);
        using var csv = CsvReader.FromText(
            Encoding.UTF8.GetString(SurveyCsvExportBuilder.Build(export)).TrimStart('﻿'), HumansCsv.ReadConfig());

        csv.Read().Should().BeTrue();

        csv.Headers.Select(header => header.Trim().ToLowerInvariant()).Should().OnlyHaveUniqueItems();
        csv.GetString("user_id").Should().Be(userId.ToString());
        for (var i = 0; i < questions.Count; i++)
            csv.GetString(i + 6).Should().Be($"Answer {i}");
    }

    private static SurveyExportQuestion Choice(Guid id, string prompt, params (string Value, string Label)[] opts) =>
        new(id, prompt, SurveyQuestionType.MultiChoice,
            opts.Select(o => new SurveyExportOption(o.Value, o.Label)).ToList());

    private static SurveyExportQuestion Text(Guid id, string prompt) =>
        new(id, prompt, SurveyQuestionType.ShortText, []);

    private static SurveyExportQuestion Grid(Guid id, string prompt) =>
        new(
            id, prompt, SurveyQuestionType.Grid,
            [new SurveyExportOption("morning", "Morning"), new SurveyExportOption("afternoon", "Afternoon")],
            GridSelectionMode.Multiple,
            [new SurveyExportGridRow("monday", "Monday")]);

    private static IReadOnlyList<string> Lines(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .TrimStart('﻿') // exports carry a UTF-8 BOM so Excel detects the encoding
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n')
            .Split('\n');

    [HumansFact]
    public void Build_CommentHeaderCollision_StaysUnique()
    {
        SurveyExportQuestion CommentedChoice(string prompt) =>
            new(Guid.NewGuid(), prompt, SurveyQuestionType.SingleChoice, [new SurveyExportOption("no", "No")], CommentPrompt: "");
        var questions = new List<SurveyExportQuestion> { CommentedChoice("Why"), CommentedChoice("Why"), Text(Guid.NewGuid(), "Why (comment)") };
        var export = new SurveyResponseExport(Guid.NewGuid(), "T", "en", questions,
            [new SurveyExportRow(Guid.NewGuid(), ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en", Submitted, null, null, [])]);
        using var csv = CsvReader.FromText(
            Encoding.UTF8.GetString(SurveyCsvExportBuilder.Build(export)).TrimStart('\uFEFF'), HumansCsv.ReadConfig());

        csv.Read().Should().BeTrue();

        csv.Headers.Select(header => header.Trim().ToLowerInvariant()).Should().OnlyHaveUniqueItems().And.HaveCount(11);
    }

    [HumansFact]
    public void Build_TextWithCommaQuoteNewline_IsQuoted()
    {
        var textId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Text(textId, "Comments")],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en", Submitted, null, null,
                    [new SurveyExportAnswer(textId, [], [], "a, \"b\"\nc", null)]),
            ]);

        var csv = Encoding.UTF8.GetString(SurveyCsvExportBuilder.Build(export));

        // Field is wrapped in quotes; the embedded quotes are doubled; the comma/newline survive inside the quoted field.
        csv.Should().Contain("\"a, \"\"b\"\"\nc\"");
    }

    [HumansFact]
    public void Build_MultiChoice_JoinsValuesWithPipe()
    {
        var choiceId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Choice(choiceId, "Pick", ("a", "Apple"), ("b", "Banana"))],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en", Submitted, null, null,
                    [new SurveyExportAnswer(choiceId, ["a", "b"], ["Apple", "Banana"], null, null)]),
            ]);

        var lines = Lines(SurveyCsvExportBuilder.Build(export));

        // Last column on the single data row is the choice cell — stable values joined by '|', not labels.
        lines[1].Should().EndWith("a|b");
        lines[1].Should().NotContain("Apple");
    }

    [HumansFact]
    public void Build_GridSelections_AreStableJson()
    {
        var gridId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Grid(gridId, "Availability")],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en", Submitted, null, null,
                    [
                        new SurveyExportAnswer(
                            gridId, [], [], null, null,
                            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                            {
                                ["monday"] = ["morning", "afternoon"],
                            },
                            [
                                new ResolvedGridSelection(
                                    "monday", "Monday",
                                    ["morning", "afternoon"],
                                    ["Morning", "Afternoon"]),
                            ]),
                    ]),
            ]);

        var csv = Encoding.UTF8.GetString(SurveyCsvExportBuilder.Build(export));

        csv.Should().Contain(@"{""""monday"""":[""""morning"""",""""afternoon""""]}");
        csv.Should().NotContain("Monday");
        csv.Should().NotContain("Morning");
    }

    [HumansFact]
    public void Build_RankedBallot_IsStableJson()
    {
        var questionId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [
                new SurveyExportQuestion(
                    questionId,
                    "Rank dates",
                    SurveyQuestionType.RankedChoice,
                    [new SurveyExportOption("a", "Apple"), new SurveyExportOption("b", "Banana")]),
            ],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                    "en", Submitted, Guid.NewGuid(), "Sparkle",
                    [
                        new SurveyExportAnswer(
                            questionId, [], [], null, null,
                            RankedBallot: new SurveyRankedBallot([["a"]], ["b"])),
                    ]),
            ]);

        var csv = Encoding.UTF8.GetString(SurveyCsvExportBuilder.Build(export));

        csv.Should().Contain("RankGroups");
        csv.Should().Contain("Rejected");
        csv.Should().Contain(@"""""a""""");
        csv.Should().Contain(@"""""b""""");
        csv.Should().NotContain("Apple");
        csv.Should().NotContain("Banana");
    }

    [HumansFact]
    public void Build_NonIdentifiedRow_LeavesIdentityBlank()
    {
        var textId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Text(textId, "Comments")],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, "en", Submitted,
                    UserId: null, UserName: null,
                    [new SurveyExportAnswer(textId, [], [], "hi", null)]),
            ]);

        var lines = Lines(SurveyCsvExportBuilder.Build(export));

        // Header: response_id,anonymity,input_method,submitted_at,user_id,user_name,Comments
        lines[0].Should().StartWith("response_id,anonymity,input_method,submitted_at,user_id,user_name");

        // user_id (col 5) and user_name (col 6) are empty for a CompletionTracked row.
        var cells = lines[1].Split(',');
        cells[4].Should().BeEmpty();
        cells[5].Should().BeEmpty();
    }

    [HumansFact]
    public void Build_IdentifiedRow_FillsIdentityColumns()
    {
        var textId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Text(textId, "Comments")],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, "en", Submitted,
                    userId, "Sparkle",
                    [new SurveyExportAnswer(textId, [], [], "hi", null)]),
            ]);

        var lines = Lines(SurveyCsvExportBuilder.Build(export));

        lines[1].Should().Contain(userId.ToString());
        lines[1].Should().Contain("Sparkle");
    }

    [HumansFact]
    public void Build_FormulaPrefixedText_IsEscaped()
    {
        var textId = Guid.NewGuid();
        var export = new SurveyResponseExport(
            Guid.NewGuid(), "T", "en",
            [Text(textId, "Comments")],
            [
                new SurveyExportRow(
                    Guid.NewGuid(), ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en", Submitted, null, null,
                    [new SurveyExportAnswer(textId, [], [], "=HYPERLINK(\"http://evil\")", null)]),
            ]);

        var lines = Lines(SurveyCsvExportBuilder.Build(export));

        // The free-text cell must not reach a spreadsheet starting with '=' —
        // the shared write config prepends an apostrophe.
        var lastCell = lines[1][(lines[1].LastIndexOf(',') + 1)..];
        lastCell.Should().NotStartWith("=");
        lastCell.Should().Contain("'=");
    }
}
