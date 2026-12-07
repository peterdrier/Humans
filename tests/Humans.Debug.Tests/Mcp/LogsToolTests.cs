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

    private void Emit(LogEventLevel level, string template, int second) =>
        _sink.Emit(new LogEvent(DateTimeOffset.UtcNow.AddSeconds(second), level, null,
            new MessageTemplateParser().Parse(template),
            [new LogEventProperty("Team", new ScalarValue(second))]));
}
