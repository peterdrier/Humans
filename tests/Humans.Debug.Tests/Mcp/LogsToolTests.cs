using AwesomeAssertions;
using Humans.Base.Logging;
using Humans.Debug.Mcp;
using Serilog.Events;
using Serilog.Parsing;

namespace Humans.Debug.Tests.Mcp;

public class LogsToolTests
{
    private readonly InMemoryLogSink _sink = new();

    [HumansFact]
    public void List_RepeatedTemplate_ReturnsOneGroupWithCount()
    {
        for (var i = 0; i < 3; i++)
            Emit(LogEventLevel.Warning, "Sync failed for {Team}", i);
        Emit(LogEventLevel.Error, "Mail bounced", 3);

        var groups = new LogsTool(_sink).List().Groups;

        groups.Should().HaveCount(2);
        groups.Should().ContainSingle(g => g.Count == 3 && g.Message == "Sync failed for 2");
    }

    [HumansFact]
    public void List_Search_KeepsOnlyMatchingGroups()
    {
        Emit(LogEventLevel.Warning, "Sync failed for {Team}", 0);
        Emit(LogEventLevel.Error, "Mail bounced", 1);

        new LogsTool(_sink).List(search: "BOUNCED").Groups.Should().ContainSingle(g => g.Message == "Mail bounced");
    }

    [HumansFact]
    public void List_LimitAboveFifty_ReturnsFifty()
    {
        for (var i = 0; i < 60; i++)
            Emit(LogEventLevel.Warning, $"Failure {i}", i);

        new LogsTool(_sink).List(limit: 500).Groups.Should().HaveCount(50);
    }

    [HumansFact]
    public void List_LongMessage_CutsAt300Characters()
    {
        Emit(LogEventLevel.Error, new string('x', 400), 0);

        new LogsTool(_sink).List().Groups.Single().Message.Should().Be(new string('x', 300) + "…");
    }

    [HumansFact]
    public void List_At_ReturnsThatEventWhole()
    {
        Emit(LogEventLevel.Warning, "Sync failed for {Team}", 0);
        Emit(LogEventLevel.Error, new string('x', 400), 5, new InvalidOperationException(new string('y', 400)));
        var tool = new LogsTool(_sink);
        var row = tool.List().Groups.Single(g => string.Equals(g.Level, "Error", StringComparison.Ordinal));

        var whole = tool.List(at: row.Last).Groups.Should().ContainSingle().Subject;

        whole.Message.Should().Be(new string('x', 400));
        whole.Error.Should().Contain(new string('y', 400));
    }

    [HumansFact]
    public void List_AtSharedSecond_ReturnsEachEvent()
    {
        var second = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero);
        foreach (var team in new[] { "Kitchen", "Gate" })
            _sink.Emit(new LogEvent(second, LogEventLevel.Warning, null,
                new MessageTemplateParser().Parse("Sync failed for {Team}"),
                [new LogEventProperty("Team", new ScalarValue(team))]));

        var rows = new LogsTool(_sink).List(at: "2026-12-11T03:00:00Z").Groups;

        rows.Select(r => r.Message).Should().BeEquivalentTo("Sync failed for \"Kitchen\"", "Sync failed for \"Gate\"");
    }

    private void Emit(LogEventLevel level, string template, int second, Exception? error = null) =>
        _sink.Emit(new LogEvent(DateTimeOffset.UtcNow.AddSeconds(second), level, error,
            new MessageTemplateParser().Parse(template),
            [new LogEventProperty("Team", new ScalarValue(second))]));
}
