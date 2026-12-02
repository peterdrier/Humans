using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Humans.Base.Extensions;
using Humans.Surveys.Contracts;

namespace Humans.Surveys.Models;

/// <summary>Question metadata appears once; answers carry only stable values that join back to it.</summary>
internal static class SurveyJsonExportBuilder
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Build(SurveyResponseExport export)
    {
        ArgumentNullException.ThrowIfNull(export);

        var compact = new
        {
            export.SurveyId,
            export.Title,
            export.DefaultCulture,
            export.Questions,
            Rows = export.Rows.Select(row => new
            {
                row.ResponseId,
                row.Anonymity,
                row.InputMethod,
                row.Culture,
                SubmittedAt = row.SubmittedAt.ToIso8601(),
                row.UserId,
                row.UserName,
                Answers = row.Answers.Select(answer => new
                {
                    answer.QuestionId,
                    SelectedValues = answer.SelectedValues.Count > 0 ? answer.SelectedValues : null,
                    answer.TextValue,
                    answer.RatingValue,
                    GridSelections = answer.GridSelections is { Count: > 0 } ? answer.GridSelections : null,
                    answer.RankedBallot,
                }).ToList(),
            }).ToList(),
        };

        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(compact, Options));
    }

}
