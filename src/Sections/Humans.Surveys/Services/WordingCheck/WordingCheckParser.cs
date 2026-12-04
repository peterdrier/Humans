using System.Text.Json;
using Humans.Surveys.Contracts;
using Humans.Surveys.Domain;

namespace Humans.Surveys.Services.WordingCheck;

/// <summary>
/// Checks the model's JSON against the draft before anything reaches the page: unknown finding codes and numbers that
/// are not questions are dropped, and a rewrite is kept only when the survey would still save with it.
/// </summary>
internal static class WordingCheckParser
{
    internal static WordingCheckResult Parse(string json, SurveyEditInput survey, SurveyAudienceFacts facts)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return WordingCheckResult.Failed(WordingCheckFailure.Unreadable, facts, "invalid_json");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return WordingCheckResult.Failed(WordingCheckFailure.Unreadable, facts, "not_an_object");

            var culture = survey.DefaultCulture;
            var title = ReadText(root, "title", survey.Title.ResolveOptional(culture, culture));
            var intro = ReadText(root, "introduction", survey.Intro.ResolveOptional(culture, culture));

            var entries = new Dictionary<int, JsonElement>();
            if (root.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in questions.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("number", out var number)
                        && number.TryGetInt32(out var n))
                        entries.TryAdd(n, entry);
                }
            }

            var items = WordingCheckPrompt.OrderedItems(survey);
            var checks = new List<WordingQuestionCheck>();
            for (var i = 0; i < items.Count; i++)
            {
                var question = items[i];
                if (question.Type == SurveyQuestionType.Information || question.Id is not { } id)
                    continue;
                var prompt = question.Prompt.ResolveOptional(culture, culture);
                if (!entries.TryGetValue(i + 1, out var entry))
                {
                    checks.Add(new WordingQuestionCheck(id, i + 1, prompt, "", [], null, null));
                    continue;
                }

                var rewrite = ReadRewrite(entry);
                if (rewrite is not null && !Fits(survey, id, rewrite))
                    rewrite = null;
                checks.Add(new WordingQuestionCheck(
                    id, i + 1, prompt,
                    String(entry, "hears") ?? "",
                    ReadFindings(entry),
                    String(entry, "offPurpose"),
                    rewrite));
            }

            return new WordingCheckResult(title, intro, checks, facts);
        }
    }

    /// <summary>
    /// The survey with one question replaced by its rewrite, or null when the question is gone or is not a question.
    /// An option whose label is unchanged keeps its stable value, so answers, "show if" and comment settings that
    /// name it still hold.
    /// </summary>
    internal static SurveyEditInput? ApplyRewrite(SurveyEditInput survey, Guid questionId, QuestionRewrite rewrite)
    {
        var old = survey.Questions.FirstOrDefault(q => q.Id == questionId);
        if (old is null || old.Type == SurveyQuestionType.Information
            || !WordingCheckPrompt.RewriteTypes.Values.Contains(rewrite.Type))
            return null;

        var culture = survey.DefaultCulture;
        LocalizedText Text(string? value) => string.IsNullOrWhiteSpace(value)
            ? LocalizedText.Empty
            : new LocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [culture] = value.Trim() });

        var isChoice = rewrite.Type is SurveyQuestionType.SingleChoice or SurveyQuestionType.MultiChoice;
        var unused = old.Options.ToList();
        var options = new List<OptionInput>();
        if (isChoice)
        {
            foreach (var (label, order) in rewrite.Options.Select((label, order) => (label.Trim(), order)))
            {
                var kept = unused.FirstOrDefault(o => string.Equals(
                    o.Label.ResolveOptional(culture, culture).Trim(), label, StringComparison.OrdinalIgnoreCase));
                if (kept is not null)
                    unused.Remove(kept);
                options.Add(kept is null
                    ? new OptionInput(null, order, Guid.NewGuid().ToString(), Text(label))
                    : kept with { Order = order, Label = Text(label) });
            }
        }

        var values = options.Select(o => o.Value).ToHashSet(StringComparer.Ordinal);
        var comment = isChoice && old.Comment is { } c && c.OptionValues.All(values.Contains) ? c : null;
        var isRating = rewrite.Type == SurveyQuestionType.Rating;
        var replaced = old with
        {
            Type = rewrite.Type,
            Prompt = Text(rewrite.Prompt),
            HelpText = Text(rewrite.HelpText),
            IsRequired = rewrite.Required,
            RatingMin = isRating ? rewrite.RatingMin : null,
            RatingMax = isRating ? rewrite.RatingMax : null,
            RatingMinLabel = isRating ? Text(rewrite.RatingMinLabel) : LocalizedText.Empty,
            RatingMaxLabel = isRating ? Text(rewrite.RatingMaxLabel) : LocalizedText.Empty,
            Options = options,
            GridSelectionMode = null,
            GridRows = null,
            InformationImages = null,
            RankedSettings = null,
            RankedUnavailableOptionValues = null,
            Comment = comment,
        };
        return survey with { Questions = survey.Questions.Select(q => q.Id == questionId ? replaced : q).ToList() };
    }

    /// <summary>True when the survey would save with this rewrite, by the same rules every save runs.</summary>
    internal static bool Fits(SurveyEditInput survey, Guid questionId, QuestionRewrite rewrite)
    {
        if (string.IsNullOrWhiteSpace(rewrite.Prompt)
            || (rewrite.Type == SurveyQuestionType.Rating && (rewrite.RatingMin is null || rewrite.RatingMax is null)))
            return false;
        var changed = ApplyRewrite(survey, questionId, rewrite);
        return changed is not null
            && SurveyDefinitionValidation.Validate(SurveyQuestionMapping.MapQuestions(Guid.Empty, changed), changed) is null;
    }

    private static WordingTextCheck? ReadText(JsonElement root, string name, string current)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Object)
            return null;
        var rewrite = String(element, "rewrite")?.Trim();
        if (string.IsNullOrEmpty(rewrite) || string.Equals(rewrite, current.Trim(), StringComparison.Ordinal))
            rewrite = null;
        return new WordingTextCheck(ReadFindings(element), rewrite);
    }

    private static List<WordingFindingItem> ReadFindings(JsonElement parent)
    {
        var findings = new List<WordingFindingItem>();
        if (!parent.TryGetProperty("findings", out var list) || list.ValueKind != JsonValueKind.Array)
            return findings;
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && String(item, "code") is { } code
                && WordingCheckPrompt.FindingCodes.TryGetValue(code, out var kind))
                findings.Add(new WordingFindingItem(kind, String(item, "why") ?? ""));
        }
        return findings;
    }

    private static QuestionRewrite? ReadRewrite(JsonElement entry)
    {
        if (!entry.TryGetProperty("rewrite", out var r) || r.ValueKind != JsonValueKind.Object
            || String(r, "type") is not { } typeName
            || !WordingCheckPrompt.RewriteTypes.TryGetValue(typeName, out var type)
            || String(r, "prompt") is not { } prompt)
            return null;

        var options = r.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Where(o => o.ValueKind == JsonValueKind.String)
                .Select(o => o.GetString()!.Trim())
                .Where(o => o.Length > 0)
                .ToList()
            : [];
        return new QuestionRewrite(
            type,
            prompt.Trim(),
            String(r, "helpText"),
            r.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
            options,
            Int(r, "ratingMin"),
            Int(r, "ratingMax"),
            String(r, "ratingMinLabel"),
            String(r, "ratingMaxLabel"));
    }

    private static string? String(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static int? Int(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
            ? n
            : null;
}
