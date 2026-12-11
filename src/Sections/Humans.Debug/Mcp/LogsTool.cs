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
/// Rows are cut to stay small; <c>at</c> asks for one moment's events whole, each on its own row.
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
        [Description("Add the top of the newest stack trace.")] bool stack = false,
        [Description("A row's last time: only that moment's events, uncut, error and trace whole.")] string? at = null)
    {
        var whole = !string.IsNullOrWhiteSpace(at);
        var lifetime = sink.GetLifetimeCounts();
        var groups = sink.GetEvents(int.MaxValue, errorsOnly ? LogEventLevel.Error : null)
            .Where(e => string.IsNullOrWhiteSpace(search) || Matches(e, search))
            .Where(e => !whole || string.Equals(At(e), at!.Trim(), StringComparison.Ordinal))
            .GroupBy(e => (e.Level, e.MessageTemplate.Text, Error: e.Exception?.GetType().FullName, Alone: whole ? e : null))
            .Select(g => (Newest: g.First(), Oldest: g.Last(), Count: g.Count()))
            .OrderByDescending(g => g.Newest.Timestamp)
            .Take(Math.Clamp(limit, 1, MaxGroups));

        return new LogsResult(
            sink.StartedAt.ToIso8601(),
            lifetime.GetValueOrDefault(LogEventLevel.Warning),
            lifetime.GetValueOrDefault(LogEventLevel.Error) + lifetime.GetValueOrDefault(LogEventLevel.Fatal),
            [.. groups.Select(g => new LogGroup(
                g.Newest.Level.ToString(),
                g.Count,
                At(g.Oldest),
                At(g.Newest),
                whole ? g.Newest.RenderMessage() : Cut(g.Newest.RenderMessage()),
                g.Newest.Exception is not { } ex ? null : whole ? ex.ToString() : Cut($"{ex.GetType().Name}: {ex.Message}"),
                !whole && stack && g.Newest.Exception?.StackTrace is { } trace ? Top(trace) : null))]);
    }

    /// <summary>To the second, as rows show it, so a row's time finds its events again.</summary>
    private static string At(LogEvent e) => Instant.FromDateTimeOffset(e.Timestamp).ToIso8601();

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
