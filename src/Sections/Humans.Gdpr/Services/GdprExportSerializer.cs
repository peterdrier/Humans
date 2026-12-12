using System.Text.Json;
using System.Text.Json.Serialization;
using Humans.Gdpr.Contracts;

namespace Humans.Gdpr.Services;

internal static class GdprExportSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Envelope fields first, then section slices.</summary>
    public static byte[] Serialize(GdprExport export)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ExportedAt"] = export.ExportedAt,
            ["UserId"] = export.UserId,
            ["MergedFromUserIds"] = export.MergedFromUserIds
        };
        foreach (var (section, data) in export.Sections)
        {
            payload[section] = data;
        }
        return JsonSerializer.SerializeToUtf8Bytes(payload, Options);
    }
}
