using System.Text;
using System.Text.Json;
using Humans.Base.Interfaces;
using Humans.LLMs.Contracts;
using Humans.Surveys.Contracts;
using Humans.Surveys.Domain;

namespace Humans.Surveys.Services.WordingCheck;

/// <summary>
/// The wording check: one model call reads the whole draft with its audience facts and returns, per question, what a
/// respondent will hear, findings and an optional rewrite. Advice only: nothing here blocks a survey from moving on.
/// </summary>
internal interface ISurveyWordingCheck : IApplicationService
{
    /// <summary>Never throws for a model failure: the result's <c>Failure</c> says why the check could not run.</summary>
    Task<WordingCheckResult> RunAsync(SurveyDetail survey, string reviewerCulture, CancellationToken ct = default);

    /// <summary>
    /// Saves one rewrite through the ordinary edit path. <paramref name="target"/> is <c>title</c>, <c>intro</c> or a
    /// question id; <paramref name="rewrite"/> is the text, or for a question the rewrite as the check page posted
    /// it. The rewritten field keeps its default-language text only, so its translations are made again.
    /// </summary>
    Task<SurveySaveResult> AcceptAsync(
        Guid surveyId, string target, string rewrite, SurveyViewer viewer, CancellationToken ct = default);
}

internal sealed class SurveyWordingCheck(
    ISurveyService surveys,
    SurveyAudience audience,
    ILLMsService llms,
    ILogger<SurveyWordingCheck> logger) : ISurveyWordingCheck
{
    internal const string Caller = "Surveys";
    internal const string TitleTarget = "title";
    internal const string IntroTarget = "intro";
    private const int MaxOutputTokens = 16000;

    /// <summary>How a question rewrite travels through the check page's accept form; a missing or null field is refused.</summary>
    internal static readonly JsonSerializerOptions RewriteJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public async Task<WordingCheckResult> RunAsync(SurveyDetail survey, string reviewerCulture, CancellationToken ct = default)
    {
        var facts = await audience.DescribeAsync(survey.Editable, survey.CreatedByUserId, ct);
        var request = new LLMRequest(
            Caller,
            Model: null,
            WordingCheckPrompt.Instructions,
            [new LLMMessage("user", WordingCheckPrompt.Request(survey.Editable, facts, reviewerCulture), null, null)],
            Tools: [],
            MaxOutputTokens,
            JsonOutputSchema: WordingCheckPrompt.Schema);

        var text = new StringBuilder();
        LLMStreamEvent? final = null;
        await foreach (var evt in llms.StreamAsync(request, ct))
        {
            text.Append(evt.TextDelta);
            if (evt.Final is not null)
                final = evt;
        }

        if (final?.Failure is { } failure)
        {
            logger.LogWarning("Wording check for survey {SurveyId} failed: {Reason}", survey.Id, failure.Reason);
            return failure.OutOfCredit
                ? WordingCheckResult.Failed(WordingCheckFailure.OutOfCredit, facts)
                : WordingCheckResult.Failed(WordingCheckFailure.CallFailed, facts, failure.Reason);
        }
        if (final is null)
            return WordingCheckResult.Failed(WordingCheckFailure.CallFailed, facts, "stream_incomplete");
        if (final.Final?.StopReason is "refusal")
            return WordingCheckResult.Failed(WordingCheckFailure.Declined, facts);
        if (final.Final?.StopReason is "max_tokens")
            return WordingCheckResult.Failed(WordingCheckFailure.CutOff, facts);

        var result = WordingCheckParser.Parse(text.ToString(), survey.Editable, facts);
        if (result.Failure is not null)
            logger.LogWarning("Wording check for survey {SurveyId} returned an answer that did not parse: {Reason}",
                survey.Id, result.FailureDetail);
        return result;
    }

    public async Task<SurveySaveResult> AcceptAsync(
        Guid surveyId, string target, string rewrite, SurveyViewer viewer, CancellationToken ct = default)
    {
        var detail = await surveys.GetForEditAsync(surveyId, ct);
        if (detail is null)
            return new(Error: new("Surveys_PreviewNotFound", "Survey not found."));

        var input = detail.Editable;
        var text = new LocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [input.DefaultCulture] = rewrite.Trim(),
        });
        SurveyEditInput? changed;
        if (string.Equals(target, TitleTarget, StringComparison.Ordinal))
            changed = input with { Title = text };
        else if (string.Equals(target, IntroTarget, StringComparison.Ordinal))
            changed = input with { Intro = text };
        else if (Guid.TryParse(target, out var questionId) && ReadRewrite(rewrite) is { } question
                 && WordingCheckParser.Fits(input, questionId, question))
            changed = WordingCheckParser.ApplyRewrite(input, questionId, question);
        else
            changed = null;

        if (changed is null || (target is TitleTarget or IntroTarget && rewrite.Trim().Length == 0))
            return new(Error: new("Surveys_Check_RewriteInvalid", "The rewrite no longer fits this survey."));
        return await surveys.UpdateAsync(surveyId, changed, viewer, ct, changeSource: "Accepted a wording check rewrite");
    }

    private static QuestionRewrite? ReadRewrite(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<QuestionRewrite>(json, RewriteJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
