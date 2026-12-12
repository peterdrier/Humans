using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace Humans.Backdoor.Mcp;

/// <summary>
/// Turns a tool's JSON result into Markdown, which costs an agent a fraction of the tokens: a list of records becomes a
/// table, one record <c>key: value</c> lines (empty fields left out) with a table after them for each list of records it holds. Text that is
/// not a JSON object or list passes through, so section tools keep returning typed records.
/// </summary>
internal static class McpMarkdown
{
    public static CallToolResult Render(CallToolResult result)
    {
        foreach (var block in result.Content.OfType<TextContentBlock>())
            block.Text = Render(block.Text);
        return result;
    }

    public static string Render(string text)
    {
        if (string.Equals(text, "null", StringComparison.Ordinal))
            return "Not found.";
        if (text.TrimStart() is not ['{' or '[', ..])
            return text;

        JsonElement json;
        try
        {
            using var document = JsonDocument.Parse(text);
            json = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return text;
        }

        return json.ValueKind == JsonValueKind.Object ? Record(json) : List(json);
    }

    public static string Table(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var text = new StringBuilder();
        Row(text, columns);
        Row(text, columns.Select(_ => "---").ToList());
        foreach (var row in rows)
            Row(text, row);
        return text.ToString().TrimEnd('\n');
    }

    private static string List(JsonElement list)
    {
        var items = list.EnumerateArray().ToList();
        if (items.Count == 0)
            return "None found.";
        if (items.All(i => i.ValueKind == JsonValueKind.Object))
            return RecordTable(items);
        return string.Join('\n', items.Select(i => "- " + Value(i)));
    }

    private static string Record(JsonElement record)
    {
        var lines = new List<string>();
        var tables = new List<string>();
        foreach (var property in record.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Null)
                continue;
            if (property.Value.ValueKind == JsonValueKind.Array
                && property.Value.EnumerateArray().Any()
                && property.Value.EnumerateArray().All(i => i.ValueKind == JsonValueKind.Object))
                tables.Add($"**{property.Name}**\n\n{RecordTable([.. property.Value.EnumerateArray()])}");
            else if (property.Value.ValueKind == JsonValueKind.Array && !property.Value.EnumerateArray().Any())
                lines.Add($"{property.Name}: none");
            else
                lines.Add($"{property.Name}: {Value(property.Value).Replace("\n", "\n  ", StringComparison.Ordinal)}");
        }

        return string.Join("\n\n", tables.Prepend(string.Join('\n', lines)).Where(s => s.Length > 0));
    }

    private static string RecordTable(IReadOnlyList<JsonElement> records)
    {
        var columns = records.SelectMany(r => r.EnumerateObject().Select(p => p.Name)).Distinct(StringComparer.Ordinal).ToList();
        return Table(columns, records.Select(r => (IReadOnlyList<string>)
            [.. columns.Select(c => r.TryGetProperty(c, out var v) ? Value(v) : string.Empty)]));
    }

    private static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Array when value.EnumerateArray().All(i => i.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) =>
            string.Join(", ", value.EnumerateArray().Select(Value)),
        _ => value.GetRawText(),
    };

    private static void Row(StringBuilder text, IReadOnlyList<string> cells) =>
        text.Append("| ").AppendJoin(" | ", cells.Select(Cell)).Append(" |\n");

    private static string Cell(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal);
}
