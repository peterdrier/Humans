using Humans.Surveys.Contracts;

namespace Humans.Surveys.Services.WordingCheck;

/// <summary>The twelve findings from Peter's list, in its order. Resource keys are <c>Surveys_Check_Finding_{name}</c>.</summary>
internal enum WordingFinding
{
    Leading,
    Assumption,
    TwoInOne,
    VagueTerms,
    AgreeDisagree,
    Negatives,
    AnswersDoNotFit,
    ChoiceGaps,
    ForcedAnswer,
    LookingGood,
    Framing,
    Recall,
}

internal sealed record WordingFindingItem(WordingFinding Kind, string Why);

/// <summary>The check of the title or the introduction. <c>Rewrite</c> is null when no rewrite is offered.</summary>
internal sealed record WordingTextCheck(IReadOnlyList<WordingFindingItem> Findings, string? Rewrite);

/// <summary>
/// One question's check. <c>Number</c> is its position among the survey's items, as the page shows it.
/// <c>Rewrite</c> is null when none is offered or the one offered would not save.
/// </summary>
internal sealed record WordingQuestionCheck(
    Guid QuestionId,
    int Number,
    string Prompt,
    string Hears,
    IReadOnlyList<WordingFindingItem> Findings,
    string? OffPurpose,
    QuestionRewrite? Rewrite);

/// <summary>
/// A whole question as the model would write it, in the survey's default language. Options are the choice labels;
/// the rating fields are set only for a rating.
/// </summary>
internal sealed record QuestionRewrite(
    SurveyQuestionType Type,
    string Prompt,
    string? HelpText,
    bool Required,
    IReadOnlyList<string> Options,
    int? RatingMin,
    int? RatingMax,
    string? RatingMinLabel,
    string? RatingMaxLabel);

/// <summary>Why a check could not run. Resource keys are <c>Surveys_Check_Failure_{name}</c>.</summary>
internal enum WordingCheckFailure
{
    OutOfCredit,
    CallFailed,
    Declined,
    CutOff,
    Unreadable,
}

/// <summary>
/// The checked answer, or <c>Failure</c> with <c>FailureDetail</c>, a short code (never the provider's message).
/// </summary>
internal sealed record WordingCheckResult(
    WordingTextCheck? Title,
    WordingTextCheck? Intro,
    IReadOnlyList<WordingQuestionCheck> Questions,
    WordingCheckFailure? Failure = null,
    string? FailureDetail = null)
{
    internal int Readings => Questions.Count(q => !string.IsNullOrWhiteSpace(q.Hears));

    public static WordingCheckResult Failed(WordingCheckFailure failure, string? detail = null) =>
        new(null, null, [], failure, detail);
}
