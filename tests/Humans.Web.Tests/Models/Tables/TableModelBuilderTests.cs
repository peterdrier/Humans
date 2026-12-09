using AwesomeAssertions;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using Humans.Base.ViewComponents;
using Microsoft.AspNetCore.Html;

namespace Humans.Web.Tests.Models.Tables;

public class TableModelBuilderTests
{
    private sealed class Row
    {
        public string Name { get; init; } = "";
        public decimal Amount { get; init; }
    }

    private static readonly List<Row> Rows = [new() { Name = "a", Amount = 1m }, new() { Name = "b", Amount = 2m }];

    [HumansFact]
    public void Build_Columns_KeepOrderHeadersFormats()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .Column("Amount", r => r.Amount, c => c.Currency().End())
            .Template("Actions", _ => new HtmlString("<a>x</a>"))
            .Build();

        table.Columns.Select(c => c.Header).Should().Equal("Name", "Amount", "Actions");
        table.Columns[1].Format.Should().Be(CellFormat.Currency);
        table.Columns[1].CellCssClass.Should().Be("text-end text-nowrap");
        table.Columns[2].Format.Should().Be(CellFormat.Template);
        table.RowCount.Should().Be(2);
        table.Mode.Should().Be(TableMode.Client);
        table.EmptyMessage.Should().Be("No results");
    }

    [HumansFact]
    public void RowData_Rendered_EncodesAttributes()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .RowData("state", r => string.Equals(r.Name, "a", StringComparison.Ordinal) ? "x\"y" : null)
            .Build();

        using var writer = new StringWriter();
        table.RowData(Rows[0]).WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
        writer.ToString().Should().Be(" data-state=\"x&quot;y\"");
    }

    [HumansFact]
    public void LinkHumanColumns_Rendered_ShowCells()
    {
        var id = Guid.NewGuid();
        var table = TableModel.For(Rows)
            .Link("Name", r => r.Name, r => $"/x?n={r.Name}&y", c => c.Code())
            .Human("Who", r => string.Equals(r.Name, "a", StringComparison.Ordinal) ? id : null, HumanLink.Admin)
            .Build();

        using var writer = new StringWriter();
        table.Columns[0].Cell(Rows[0]).WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
        writer.ToString().Should().Be("<a href=\"/x?n=a&amp;y\"><code>a</code></a>");
        table.Columns[1].Human(Rows[0]).Should().Be(new HumanCell(id, HumanLayout.Text, HumanLink.Admin));
        table.Columns[1].Human(Rows[1]).Should().BeNull();
        table.Columns[0].Human(Rows[0]).Should().BeNull();
    }

    [HumansFact]
    public void ServerMode_Built_CapturesSortPagerFields()
    {
        var pager = new PagerViewModel(totalPages: 3, currentPage: 1, action: "Index");
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name, c => c.Sort("name"))
            .SearchBox("search", "abc", "Find...")
            .ServerMode("name", sortDesc: true, pager)
            .HiddenField("pageSize", "25")
            .Empty("Nothing here")
            .Build();

        table.Mode.Should().Be(TableMode.Server);
        table.SortBy.Should().Be("name");
        table.SortDesc.Should().BeTrue();
        table.Pager.Should().BeSameAs(pager);
        table.HiddenFields.Should().ContainKey("pageSize").WhoseValue.Should().Be("25");
        table.HasSearchBox.Should().BeTrue();
        table.SearchValue.Should().Be("abc");
        table.SearchPlaceholder.Should().Be("Find...");
        table.EmptyMessage.Should().Be("Nothing here");
        table.Columns[0].SortKey.Should().Be("name");
    }

    [HumansFact]
    public void Sort_DescendingFirst_IsCaptured()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name, c => c.Sort("name"))
            .Column("Amount", r => r.Amount, c => c.Sort("amount", descendingFirst: true))
            .Build();

        table.Columns[0].SortDescFirst.Should().BeFalse();
        table.Columns[1].SortDescFirst.Should().BeTrue();
    }

    [HumansFact]
    public void RowHrefCss_Rendered_UseTypedLambdas()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .RowHref(r => $"/x/{r.Name}")
            .RowCss(r => r.Amount > 1m ? "table-warning" : null)
            .Build();

        table.RowHref(Rows[0]).Should().Be("/x/a");
        table.RowCss(Rows[0]).Should().BeNull();
        table.RowCss(Rows[1]).Should().Be("table-warning");
    }

    [HumansFact]
    public void Footer_EachCall_AddsRow()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .Footer(new TableFooterCell("Total"), new TableFooterCell("3.00", "text-end"))
            .Footer(new TableFooterCell("Balance"), new TableFooterCell("0.00", "text-end"))
            .Build();

        table.FooterRows.Should().HaveCount(2);
        table.FooterRows[0][1].CssClass.Should().Be("text-end");
        table.FooterRows[1][0].Text.Should().Be("Balance");
    }

    [HumansFact]
    public void ActInPlace_WithId_MarksTable()
    {
        var table = TableModel.For(Rows).Column("Name", r => r.Name).Id("t").ActInPlace().Build();

        table.ActInPlace.Should().BeTrue();
    }

    [HumansFact]
    public void ActInPlace_NotCalled_StaysOff()
    {
        TableModel.For(Rows).Column("Name", r => r.Name).Build().ActInPlace.Should().BeFalse();
    }

    [HumansFact]
    public void ActInPlace_WithoutId_Builds()
    {
        var table = TableModel.For(Rows).Column("Name", r => r.Name).ActInPlace().Build();

        table.ActInPlace.Should().BeTrue();
        table.Id.Should().BeNull();
    }

    [HumansFact]
    public void Build_Default_HeaderNoDetailNoGroups()
    {
        var table = TableModel.For(Rows).Column("Name", r => r.Name).Build();

        table.NoHeader.Should().BeFalse();
        table.HasDetail.Should().BeFalse();
        table.Detail(Rows[0]).Should().BeNull();
        table.Grouped.Should().BeFalse();
        table.GroupKey(Rows[0]).Should().BeNull();
    }

    [HumansFact]
    public void NoHeader_Called_HidesHeader()
    {
        var table = TableModel.For(Rows).Column("Name", r => r.Name).NoHeader().Build();

        table.NoHeader.Should().BeTrue();
    }

    [HumansFact]
    public void Detail_Content_RendersHtml()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .Detail(r => new HtmlString($"<p>{r.Name}</p>"))
            .Build();

        table.HasDetail.Should().BeTrue();
        Render(table.Detail(Rows[0])!).Should().Be("<p>a</p>");
    }

    [HumansFact]
    public void Detail_NullOrBlank_HasNoDetail()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .Detail(r => string.Equals(r.Name, "a", StringComparison.Ordinal) ? null : new HtmlString(" \t "))
            .Build();

        table.HasDetail.Should().BeTrue();
        table.Detail(Rows[0]).Should().BeNull();
        table.Detail(Rows[1]).Should().BeNull();
    }

    [HumansFact]
    public void GroupBy_NoHeadingTemplate_ShowsEncodedKey()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .GroupBy(r => r.Amount > 1m ? "Big & bold" : "Small")
            .Build();

        table.Grouped.Should().BeTrue();
        table.GroupKey(Rows[0]).Should().Be("Small");
        Render(table.GroupHeading(Rows[1])).Should().Be("Big &amp; bold");
    }

    [HumansFact]
    public void GroupBy_HeadingTemplate_RendersTemplate()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name)
            .GroupBy(r => r.Name, r => new HtmlString($"<strong>{r.Name}</strong>"))
            .Build();

        Render(table.GroupHeading(Rows[0])).Should().Be("<strong>a</strong>");
    }

    [HumansFact]
    public void Phone_Undeclared_IsNull()
    {
        var table = TableModel.For(Rows).Column("Name", r => r.Name).Build();

        table.Columns[0].Phone.Should().BeNull();
    }

    [HumansFact]
    public void Phone_Declared_SetsPriority()
    {
        var table = TableModel.For(Rows)
            .Column("Name", r => r.Name, c => c.Phone(PhonePriority.Primary))
            .Column("Amount", r => r.Amount, c => c.Currency().Phone(PhonePriority.Detail))
            .Template("", _ => new HtmlString("<a>x</a>"), c => c.NoSort().Phone(PhonePriority.Action))
            .Build();

        table.Columns.Select(c => c.Phone).Should().Equal(PhonePriority.Primary, PhonePriority.Detail, PhonePriority.Action);
    }

    private static string Render(IHtmlContent content)
    {
        using var writer = new StringWriter();
        content.WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
        return writer.ToString();
    }
}
