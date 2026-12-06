using Humans.Surveys.Domain;

namespace Humans.Surveys.Services;

/// <summary>Which authored text a <see cref="SurveyText"/> is; the Translate page labels each kind.</summary>
internal enum SurveyTextKind
{
    Title,
    Intro,
    ThankYou,
    EmailSubject,
    EmailMessage,
    Prompt,
    HelpText,
    MinLabel,
    MaxLabel,
    CommentPrompt,
    Option,
    GridRow,
    ImageLabel,
    ImageAltText,
}

/// <summary>
/// One authored text of a survey. <c>Key</c> stays the same across saves for the same field, so translations can be
/// matched to it; <c>QuestionNumber</c> counts from 1 and is null for survey-level text.
/// </summary>
internal sealed record SurveyText(string Key, SurveyTextKind Kind, int? QuestionNumber, LocalizedText Text);

/// <summary>Walks every translatable text of a survey definition, in the order a respondent meets it.</summary>
internal static class SurveyTexts
{
    public static IReadOnlyList<SurveyText> List(SurveyEditInput survey)
    {
        var texts = new List<SurveyText>();
        Map(survey, text =>
        {
            texts.Add(text);
            return text.Text;
        });
        return texts;
    }

    /// <summary>Rebuilds the survey with each text replaced by what <paramref name="map"/> returns for it.</summary>
    public static SurveyEditInput Map(SurveyEditInput survey, Func<SurveyText, LocalizedText> map)
    {
        LocalizedText At(string key, SurveyTextKind kind, LocalizedText text, int? number = null)
            => map(new SurveyText(key, kind, number, text));

        var title = At("title", SurveyTextKind.Title, survey.Title);
        var intro = At("intro", SurveyTextKind.Intro, survey.Intro);
        var thankYou = At("thank-you", SurveyTextKind.ThankYou, survey.ThankYou);
        var subject = At("email-subject", SurveyTextKind.EmailSubject, survey.InvitationEmailSubject);
        var message = At("email-message", SurveyTextKind.EmailMessage, survey.InvitationEmailMessage);
        var questions = survey.Questions.Select((question, index) =>
        {
            var number = index + 1;
            var q = $"q.{question.Id?.ToString() ?? $"new{index}"}";
            return question with
            {
                Prompt = At($"{q}.prompt", SurveyTextKind.Prompt, question.Prompt, number),
                HelpText = At($"{q}.help", SurveyTextKind.HelpText, question.HelpText, number),
                RatingMinLabel = At($"{q}.min", SurveyTextKind.MinLabel, question.RatingMinLabel, number),
                RatingMaxLabel = At($"{q}.max", SurveyTextKind.MaxLabel, question.RatingMaxLabel, number),
                Comment = question.Comment is { } comment
                    ? new SurveyCommentSettings(
                        At($"{q}.comment", SurveyTextKind.CommentPrompt, comment.Prompt, number), comment.OptionValues)
                    : null,
                Options = question.Options
                    .Select(option => option with
                    {
                        Label = At($"{q}.option.{option.Value}", SurveyTextKind.Option, option.Label, number),
                    })
                    .ToList(),
                GridRows = question.GridRows?
                    .Select(row => row with
                    {
                        Label = At($"{q}.row.{row.Value}", SurveyTextKind.GridRow, row.Label, number),
                    })
                    .ToList(),
                InformationImages = question.InformationImages?
                    .Select((image, imageIndex) =>
                    {
                        var i = $"{q}.image.{image.Id?.ToString() ?? $"new{imageIndex}"}";
                        return image with
                        {
                            Label = At($"{i}.label", SurveyTextKind.ImageLabel, image.Label, number),
                            AltText = At($"{i}.alt", SurveyTextKind.ImageAltText, image.AltText, number),
                        };
                    })
                    .ToList(),
            };
        }).ToList();

        return survey with
        {
            Title = title,
            Intro = intro,
            ThankYou = thankYou,
            InvitationEmailSubject = subject,
            InvitationEmailMessage = message,
            Questions = questions,
        };
    }

    /// <summary>
    /// A field whose default-language text changed keeps only that text, so its old translations never describe
    /// words that are gone. Translations of unchanged fields stay.
    /// </summary>
    public static SurveyEditInput DropStaleTranslations(SurveyEditInput saved, SurveyEditInput edited)
    {
        var culture = edited.DefaultCulture;
        var before = List(saved).ToDictionary(text => text.Key, text => Text(text.Text, culture), StringComparer.Ordinal);
        return Map(edited, text =>
        {
            var now = Text(text.Text, culture);
            var unchanged = before.TryGetValue(text.Key, out var was) && string.Equals(was, now, StringComparison.Ordinal);
            return unchanged || text.Text.Values.Count == 0
                ? text.Text
                : new LocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [culture] = now });
        });
    }

    /// <summary>The trimmed text in <paramref name="culture"/>, or "" when it has none.</summary>
    /// <remarks>Stored text can hold a null for a language, so the value is checked as well as the key.</remarks>
    public static string Text(LocalizedText text, string culture)
        => text.Values.TryGetValue(culture, out var value) && value is not null ? value.Trim() : string.Empty;
}
