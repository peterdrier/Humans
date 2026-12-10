using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Humans.Surveys.Contracts;
using Humans.Surveys.Domain;

namespace Humans.Surveys.Services.WordingCheck;

/// <summary>
/// What the wording check sends: fixed instructions, the JSON schema the answer must match, and the draft with its
/// audience facts. The author's intent is never sent: the point is a reading independent of it.
/// </summary>
internal static class WordingCheckPrompt
{
    internal const string Instructions = """
                                         You review the wording of a survey before it is sent, so that its answers come back usable. You catch
                                         questions that respondents will read differently from what the author meant, and questions that push people
                                         toward an answer.

                                         A person answering a survey question goes through four stages: understand the question, recall what is
                                         relevant, form a judgement, and pick an answer from those offered (Tourangeau, Rips and Rasinski, 2000).
                                         Misreading happens at the first stage; bias at the last two. Review both, the way an expert applies the
                                         QAS-99 appraisal checklist (Willis and Lessler): reading, instructions, clarity, assumptions, knowledge and
                                         memory, sensitivity and bias, response categories.

                                         The draft arrives as JSON: the title, introduction, invitation email, thank-you text and every item in order.
                                         Items of kind "information" are context the respondent reads; do not review them. Every item of kind
                                         "question" gets exactly one entry in your answer, with the same number.

                                         For each question:
                                         1. "hears": one or two plain sentences, written as a person in this audience would read the question, as in a
                                            cognitive interview. Where two reasonable people would read it differently, give the second reading too.
                                         2. "findings": only real problems, each a code from the list below and one sentence ("why") on why it matters
                                            for this audience. A question with no problems gets no findings. Never invent findings to look thorough.
                                         3. "rewrite": when a rewrite fixes a finding, the whole question as it should be: the wording and the
                                            answers together. If new wording no longer fits the old answers, change the answers too, and the other way
                                            round; the answer type may change. Otherwise null.
                                         4. "offPurpose": one sentence if the question does not serve the survey's stated purpose (from its title and
                                            introduction); otherwise null.

                                         Finding codes:
                                         - leading: leading or loaded wording; the wording signals which answer is wanted.
                                         - assumption: built-in assumption; the question takes something as given ("How much has X improved Y?"), so
                                           anyone for whom it is not true has no honest answer.
                                         - two_in_one: two questions in one ("easy to use and useful").
                                         - vague_terms: vague or local terms ("regularly", "the tools", "leadership"), jargon one group uses and
                                           another does not.
                                         - agree_disagree: an agree/disagree statement. A share of people agree with whatever is put to them, more so
                                           when the asker is senior (Saris et al., 2010). Prefer answers that name the thing measured ("How much time
                                           do you have?" None to More than enough).
                                         - negatives: negatives and double negatives.
                                         - answers_do_not_fit: the question and its answers do not fit together: the scale labels answer a different
                                           question (a frequency question on a satisfaction scale), a scale has more positive than negative points, or
                                           its labels are not evenly spaced.
                                         - choice_gaps: the choice list has gaps or overlaps: a real answer is missing, two options mean the same
                                           thing, or ranges overlap. Suggest "Other" or "None of these" only when the list cannot cover every real
                                           answer: "Which department do you work with most: A, B, C" needs an "Other"; "Which weekday suits you: Monday
                                           to Friday" is a closed set and needs nothing added.
                                         - forced_answer: a required question with no "cannot say" or "does not apply" makes people with no view invent
                                           one.
                                         - looking_good: wanting to look good. On sensitive topics (their coordinator or manager, workload, morale,
                                           intent to leave, their own performance) people give the answer that reflects well on them. Stronger when
                                           answers are named and when a reader has power over the respondent. Language models miss this one most
                                           often: check every question for it against the audience facts.
                                         - framing: a title, introduction or earlier question that says what the author hopes to find, or sets a mood
                                           for what follows.
                                         - recall: asks about a period too long or too vague to remember accurately.

                                         Also review the title and the introduction: findings (usually framing) and, when it helps, a rewrite of the
                                         text. Otherwise empty findings and a null rewrite.

                                         Use the audience facts, which were worked out from the system's own data; never guess facts that are not
                                         given. Across a whole organisation, terms clear in one team are read differently in another, and questions
                                         that apply only to some roles need a "does not apply to me" answer. In a single small team, shared jargon is
                                         fine but candour is the risk, most of all when named answers are read by someone who coordinates the
                                         respondents. There, say so on sensitive questions and offer a version that asks about events ("In the last
                                         month, how many one-to-ones took place as planned?") instead of verdicts ("Does your coordinator support
                                         you?"). The survey may later be machine-translated into the recipients' languages: flag idioms and terms that
                                         will translate badly as vague_terms.

                                         Example. "How much has the new process improved your productivity?", required, five-point scale Very unhappy
                                         to Very happy, sent to 9 people in one team whose named answers their coordinator reads.
                                         hears: "The new process has made me more productive. By how much? Someone who saw no change has no true
                                         answer."
                                         findings: assumption, answers_do_not_fit (the scale measures happiness, the question asks how much),
                                         forced_answer.
                                         rewrite: "What effect, if any, has the new process had on how much you get done?", single choice: Much less,
                                         Less, No change, More, Much more, I have not used it.

                                         Rewrites: type is one of single_choice, multiple_choice, short_text, long_text, rating. Choice types list
                                         their answers in "options" (at least one); other types give an empty list. A rating sets ratingMin and
                                         ratingMax (ratingMin below ratingMax) and may label both ends; other types set all four rating fields to null.
                                         Write every rewrite in the survey's default language. Write "hears", "why" and "offPurpose" in the reviewer's
                                         language given in the request.
                                         """;

    private const string FindingsSchema = """
                                          {
                                            "type": "array",
                                            "items": {
                                              "type": "object",
                                              "additionalProperties": false,
                                              "required": ["code", "why"],
                                              "properties": {
                                                "code": { "type": "string", "enum": ["leading", "assumption", "two_in_one", "vague_terms", "agree_disagree", "negatives", "answers_do_not_fit", "choice_gaps", "forced_answer", "looking_good", "framing", "recall"] },
                                                "why": { "type": "string" }
                                              }
                                            }
                                          }
                                          """;

    private const string TextSchema = $$"""
                                        {
                                          "type": "object",
                                          "additionalProperties": false,
                                          "required": ["findings", "rewrite"],
                                          "properties": {
                                            "findings": {{FindingsSchema}},
                                            "rewrite": { "type": ["string", "null"] }
                                          }
                                        }
                                        """;

    /// <summary>Written out in full, without <c>$ref</c>, so it stays within what structured output accepts.</summary>
    internal const string Schema = $$"""
                                     {
                                       "type": "object",
                                       "additionalProperties": false,
                                       "required": ["title", "introduction", "questions"],
                                       "properties": {
                                         "title": {{TextSchema}},
                                         "introduction": {{TextSchema}},
                                         "questions": {
                                           "type": "array",
                                           "items": {
                                             "type": "object",
                                             "additionalProperties": false,
                                             "required": ["number", "hears", "findings", "rewrite", "offPurpose"],
                                             "properties": {
                                               "number": { "type": "integer" },
                                               "hears": { "type": "string" },
                                               "findings": {{FindingsSchema}},
                                               "offPurpose": { "type": ["string", "null"] },
                                               "rewrite": {
                                                 "anyOf": [
                                                   { "type": "null" },
                                                   {
                                                     "type": "object",
                                                     "additionalProperties": false,
                                                     "required": ["type", "prompt", "helpText", "required", "options", "ratingMin", "ratingMax", "ratingMinLabel", "ratingMaxLabel"],
                                                     "properties": {
                                                       "type": { "type": "string", "enum": ["single_choice", "multiple_choice", "short_text", "long_text", "rating"] },
                                                       "prompt": { "type": "string" },
                                                       "helpText": { "type": ["string", "null"] },
                                                       "required": { "type": "boolean" },
                                                       "options": { "type": "array", "items": { "type": "string" } },
                                                       "ratingMin": { "type": ["integer", "null"] },
                                                       "ratingMax": { "type": ["integer", "null"] },
                                                       "ratingMinLabel": { "type": ["string", "null"] },
                                                       "ratingMaxLabel": { "type": ["string", "null"] }
                                                     }
                                                   }
                                                 ]
                                               }
                                             }
                                           }
                                         }
                                       }
                                     }
                                     """;

    internal static readonly IReadOnlyDictionary<string, WordingFinding> FindingCodes =
        new Dictionary<string, WordingFinding>(StringComparer.Ordinal)
        {
            ["leading"] = WordingFinding.Leading,
            ["assumption"] = WordingFinding.Assumption,
            ["two_in_one"] = WordingFinding.TwoInOne,
            ["vague_terms"] = WordingFinding.VagueTerms,
            ["agree_disagree"] = WordingFinding.AgreeDisagree,
            ["negatives"] = WordingFinding.Negatives,
            ["answers_do_not_fit"] = WordingFinding.AnswersDoNotFit,
            ["choice_gaps"] = WordingFinding.ChoiceGaps,
            ["forced_answer"] = WordingFinding.ForcedAnswer,
            ["looking_good"] = WordingFinding.LookingGood,
            ["framing"] = WordingFinding.Framing,
            ["recall"] = WordingFinding.Recall,
        };

    internal static readonly IReadOnlyDictionary<string, SurveyQuestionType> RewriteTypes =
        new Dictionary<string, SurveyQuestionType>(StringComparer.Ordinal)
        {
            ["single_choice"] = SurveyQuestionType.SingleChoice,
            ["multiple_choice"] = SurveyQuestionType.MultiChoice,
            ["short_text"] = SurveyQuestionType.ShortText,
            ["long_text"] = SurveyQuestionType.LongText,
            ["rating"] = SurveyQuestionType.Rating,
        };

    /// <summary>The survey's items in the order respondents meet them; an item's number is its index plus one.</summary>
    internal static IReadOnlyList<QuestionInput> OrderedItems(SurveyEditInput survey) => survey.Questions.OrderBy(q => q.PageNumber).ThenBy(q => q.Order).ToList();

    internal static string Request(SurveyEditInput survey, SurveyAudienceFacts facts, string reviewerLanguage)
    {
        var culture = survey.DefaultCulture;
        string? Text(LocalizedText text) => text.ResolveOptional(culture, culture) is { Length: > 0 } value ? value : null;

        var items = OrderedItems(survey);
        var numbers = items.Select((q, i) => (q.Id, Number: i + 1))
            .Where(pair => pair.Id is not null)
            .ToDictionary(pair => pair.Id!.Value, pair => pair.Number);

        var itemNodes = new JsonArray();
        for (var i = 0; i < items.Count; i++)
        {
            var q = items[i];
            var node = new JsonObject { ["number"] = i + 1 };
            if (q.Type == SurveyQuestionType.Information)
            {
                node["kind"] = "information";
                node["text"] = Text(q.HelpText);
                itemNodes.Add(node);
                continue;
            }

            node["kind"] = "question";
            node["type"] = TypeName(q);
            node["prompt"] = Text(q.Prompt);
            node["helpText"] = Text(q.HelpText);
            node["required"] = q.IsRequired;
            var options = q.Options.OrderBy(o => o.Order).Select(o => (JsonNode?)Text(o.Label)).ToArray();
            if (q.Type == SurveyQuestionType.Grid)
            {
                node["gridRows"] = new JsonArray((q.GridRows ?? []).Select(r => (JsonNode?)Text(r.Label)).ToArray());
                node["gridColumns"] = new JsonArray(options);
                node["oneAnswerPerRow"] = q.GridSelectionMode == GridSelectionMode.Single;
            }
            else if (q.Type is SurveyQuestionType.SingleChoice or SurveyQuestionType.MultiChoice or SurveyQuestionType.RankedChoice)
            {
                node["options"] = new JsonArray(options);
            }
            if (q.Type == SurveyQuestionType.Rating)
            {
                node["scale"] = new JsonObject
                {
                    ["min"] = q.RatingMin ?? 1,
                    ["max"] = q.RatingMax ?? 5,
                    ["minLabel"] = Text(q.RatingMinLabel),
                    ["maxLabel"] = Text(q.RatingMaxLabel),
                };
            }
            if (q.Comment is { } comment)
                node["commentBoxPrompt"] = Text(comment.Prompt);
            if (q.ShowIf is { Clauses.Count: > 0 } showIf)
                node["shownOnlyIf"] = DescribeShowIf(showIf, items, numbers, Text);
            itemNodes.Add(node);
        }

        var request = new JsonObject
        {
            ["reviewerLanguage"] = LanguageName(reviewerLanguage),
            ["surveyDefaultLanguage"] = LanguageName(culture),
            ["survey"] = new JsonObject
            {
                ["title"] = Text(survey.Title),
                ["introduction"] = Text(survey.Intro),
                ["invitationEmailSubject"] = Text(survey.InvitationEmailSubject),
                ["invitationEmailMessage"] = Text(survey.InvitationEmailMessage),
                ["thankYou"] = Text(survey.ThankYou),
                ["items"] = itemNodes,
            },
            ["audience"] = AudienceNode(facts),
        };
        return request.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string TypeName(QuestionInput q) =>
        q.Type switch
        {
            SurveyQuestionType.SingleChoice => "single_choice",
            SurveyQuestionType.MultiChoice => "multiple_choice",
            SurveyQuestionType.ShortText => "short_text",
            SurveyQuestionType.LongText => "long_text",
            SurveyQuestionType.Rating => "rating",
            SurveyQuestionType.Grid => "grid",
            SurveyQuestionType.RankedChoice => "ranked_choice",
            _ => q.Type.ToString(),
        };

    private static string DescribeShowIf(
        BranchCondition condition,
        IReadOnlyList<QuestionInput> items,
        IReadOnlyDictionary<Guid, int> numbers,
        Func<LocalizedText, string?> text)
    {
        var clauses = condition.Clauses.Select(clause =>
        {
            var number = numbers.TryGetValue(clause.QuestionId, out var n) ? n.ToString(CultureInfo.InvariantCulture) : "?";
            var source = items.FirstOrDefault(q => q.Id == clause.QuestionId);
            var labels = clause.OptionValues
                .Select(value => source?.Options.FirstOrDefault(o => string.Equals(o.Value, value, StringComparison.Ordinal)))
                .Select(option => option is null ? "?" : $"\"{text(option.Label)}\"");
            return clause.Operator switch
            {
                BranchOperator.Is => $"question {number} is answered {string.Join(" or ", labels)}",
                BranchOperator.IsNot => $"question {number} is not answered {string.Join(" or ", labels)}",
                BranchOperator.Answered => $"question {number} is answered",
                _ => $"question {number} is not answered",
            };
        });
        return string.Join(condition.Combine == BranchCombine.All ? " and " : " or ", clauses);
    }

    private static JsonObject AudienceNode(SurveyAudienceFacts facts)
    {
        string Count(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
        return new JsonObject
        {
            ["who"] = facts.Audience,
            ["invitedRecipients"] = facts.RecipientCount is null ? "none" : Count(facts.RecipientCount),
            ["publicLink"] = facts.HasPublicLink
                ? "Also open to anyone with the public link: how many will answer through it is unknown."
                : "No public link.",
            ["teamsTheRecipientsBelongTo"] = Count(facts.RecipientTeamCount),
            ["anonymity"] = facts.Anonymity,
            ["whoReadsNamedAnswers"] = facts.AuthorReadsAfterClose
                ? $"{facts.NamedAnswerReaders} people who oversee all surveys (survey admins, system admins, the Board), while the survey is open and after; and the author, once it closes."
                : $"{facts.NamedAnswerReaders} people who oversee all surveys (survey admins, system admins, the Board), the author among them.",
            ["recipientsTheAuthorCoordinates"] = Count(facts.RecipientsCoordinatedByAuthor),
            ["readersWhoCoordinateRecipients"] = facts.ReadersWhoCoordinateRecipients,
            ["recipientsCoordinatedByReaders"] = Count(facts.RecipientsCoordinatedByReaders),
            ["recipientPreferredLanguages"] = new JsonObject(facts.RecipientLanguages
                .GroupBy(pair => LanguageName(pair.Key), StringComparer.Ordinal)
                .Select(group => KeyValuePair.Create(group.Key, group.Sum(pair => pair.Value)))
                .OrderByDescending(pair => pair.Value)
                .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
        };
    }

    private static string LanguageName(string culture)
    {
        try
        {
            return CultureInfo.GetCultureInfo(culture).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return culture;
        }
    }
}
