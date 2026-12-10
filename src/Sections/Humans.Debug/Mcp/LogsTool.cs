using System.ComponentModel;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Base.Logging;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using NodaTime;
using Serilog.Events;

namespace Humans.Debug.Mcp;

/// <summary>
/// What <c>/Debug/Logs</c> shows, grouped: one row per message template and exception type, so a warning repeated a
/// thousand times costs one row. The buffer is process-local and empties on every deploy, hence <c>Since</c>.
/// </summary>
[McpServerToolType]
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
internal sealed class LogsTool(InMemoryLogSink sink)
{
    private const int MaxGroups = 50;
    private const int MaxText = 300;
    private const int StackLines = 8;

    [McpServerTool(Name = "logs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent warnings and errors since the last restart, grouped by message, latest first.")]
    public LogsResult List(
        [Description("Errors only.")] bool errorsOnly = false,
        [Description("Words in the message or error.")] string? search = null,
        [Description("Groups to return, 1 to 50. Default 20.")] int limit = 20,
        [Description("Add the top of the newest stack trace.")] bool stack = false)
    {
        var lifetime = sink.GetLifetimeCounts();
        var groups = sink.GetEvents(int.MaxValue, errorsOnly ? LogEventLevel.Error : null)
            .Where(e => string.IsNullOrWhiteSpace(search) || Matches(e, search))
            .GroupBy(e => (e.Level, e.MessageTemplate.Text, Error: e.Exception?.GetType().FullName))
            .Select(g => (Newest: g.First(), Oldest: g.Last(), Count: g.Count()))
            .OrderByDescending(g => g.Newest.Timestamp)
            .Take(Math.Clamp(limit, 1, MaxGroups));

        return new LogsResult(
            Instant.FromDateTimeOffset(sink.StartedAt).ToIso8601(),
            lifetime.GetValueOrDefault(LogEventLevel.Warning),
            lifetime.GetValueOrDefault(LogEventLevel.Error) + lifetime.GetValueOrDefault(LogEventLevel.Fatal),
            [.. groups.Select(g => new LogGroup(
                g.Newest.Level.ToString(),
                g.Count,
                Instant.FromDateTimeOffset(g.Oldest.Timestamp).ToIso8601(),
                Instant.FromDateTimeOffset(g.Newest.Timestamp).ToIso8601(),
                Cut(g.Newest.RenderMessage()),
                g.Newest.Exception is { } ex ? Cut($"{ex.GetType().Name}: {ex.Message}") : null,
                stack && g.Newest.Exception?.StackTrace is { } trace ? Top(trace) : null))]);
    }

    private static bool Matches(LogEvent e, string search) =>
        e.RenderMessage().Contains(search, StringComparison.OrdinalIgnoreCase)
        || e.Exception?.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    private static string Cut(string text) => text.Length <= MaxText ? text : text[..MaxText] + "…";

    private static string Top(string trace) =>
        string.Join('\n', trace.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(StackLines).Select(l => l.Trim()));
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record LogsResult(string Since, long Warnings, long Errors, IReadOnlyList<LogGroup> Groups);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record LogGroup(string Level, int Count, string First, string Last, string Message, string? Error, string? Stack);
