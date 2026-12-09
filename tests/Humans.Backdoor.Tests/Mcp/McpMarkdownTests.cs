using AwesomeAssertions;
using Humans.Backdoor.Mcp;

namespace Humans.Backdoor.Tests.Mcp;

public sealed class McpMarkdownTests
{
    [HumansFact]
    public void Render_ListOfRecords_IsTable() =>
        McpMarkdown.Render("""[{"id":1,"name":"Ann"},{"id":2,"name":null,"late":true}]""")
            .Should().Be("| id | name | late |\n| --- | --- | --- |\n| 1 | Ann |  |\n| 2 |  | true |");

    [HumansFact]
    public void Render_Record_IsKeyValueLines() =>
        McpMarkdown.Render("""{"name":"Ann","roles":["Admin","Board"],"note":null}""")
            .Should().Be("name: Ann\nroles: Admin, Board\nnote: ");

    [HumansFact]
    public void Render_RecordHoldingRecords_AddsSubTable() =>
        McpMarkdown.Render("""{"zone":"UTC","jobs":[{"id":"a"},{"id":"b"}],"empty":[]}""")
            .Should().Be("zone: UTC\nempty: \n\n**jobs**\n\n| id |\n| --- |\n| a |\n| b |");

    [HumansFact]
    public void Render_CellBreakers_Escaped() =>
        McpMarkdown.Render("""[{"text":"a|b\nc"}]""")
            .Should().Be("| text |\n| --- |\n| a\\|b<br>c |");

    [HumansFact]
    public void Render_MultilineValue_IndentsContinuation() =>
        McpMarkdown.Render("""{"description":"one\ntwo"}""").Should().Be("description: one\n  two");

    [HumansFact]
    public void Render_Null_IsEmpty() => McpMarkdown.Render("null").Should().BeEmpty();

    [HumansFact]
    public void Render_PlainText_PassesThrough() =>
        McpMarkdown.Render("[draft] all good.").Should().Be("[draft] all good.");
}
