using System.Text.Encodings.Web;
using Humans.Base;
using Humans.Base.Models.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;

namespace Humans.Web.Tests.Views;

public sealed class TableViewTests
{
    [HumansFact]
    public async Task EmptyTable_DefaultMessage_UsesTranslation()
    {
        var table = TableModel.For(Array.Empty<object>()).Column("Name", row => row).Build();

        var rendered = await RenderAsync(table);

        Assert.Contains(HtmlEncoder.Default.Encode("Keine Daten zum Anzeigen."), rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("No results", rendered, StringComparison.Ordinal);
    }

    [HumansFact]
    public async Task ClientTable_Filtering_RendersNoMatchStatus()
    {
        var table = TableModel.For(["Alpha"])
            .Column("Name", row => row, c => c.TextFilter()).Build();

        var rendered = await RenderAsync(table);

        Assert.Contains("data-table-no-matches role=\"status\" hidden", rendered, StringComparison.Ordinal);
        Assert.Contains(HtmlEncoder.Default.Encode("Keine passenden Ergebnisse. Ändere oder entferne die Filter."),
            rendered, StringComparison.Ordinal);
    }

    [HumansFact]
    public async Task EmptyTable_CustomMessage_RendersEncodedText()
    {
        var table = TableModel.For(Array.Empty<object>()).Column("Name", row => row)
            .Empty("No bookings <yet>").Build();

        var rendered = await RenderAsync(table);

        Assert.Contains(HtmlEncoder.Default.Encode("No bookings <yet>"), rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Keine Daten zum Anzeigen.", rendered, StringComparison.Ordinal);
    }

    [HumansTheory]
    [InlineData(false, "asc", "ascending", " ▲")]
    [InlineData(true, "desc", "descending", " ▼")]
    public async Task ClientTable_InitialSort_RendersDirection(bool descending, string direction, string aria, string arrow)
    {
        var table = TableModel.For(["Beta", "Alpha"])
            .Column("Name", row => row, c => c.Sort("name"))
            .Column("Other", row => row)
            .Build("name", sortDesc: descending);

        var rendered = await RenderAsync(table);

        Assert.Contains($"data-sort-dir=\"{direction}\"", rendered, StringComparison.Ordinal);
        Assert.Contains($"aria-sort=\"{aria}\"", rendered, StringComparison.Ordinal);
        Assert.Contains(HtmlEncoder.Default.Encode(arrow), rendered, StringComparison.Ordinal);
        Assert.Equal(1, rendered.Split("aria-sort=", StringSplitOptions.None).Length - 1);
        Assert.True(rendered.IndexOf("Beta", StringComparison.Ordinal) < rendered.IndexOf("Alpha", StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task ClientTable_UnspecifiedOrder_ShowsNoDirection()
    {
        var table = TableModel.For(["Beta", "Alpha"])
            .Column("Name", row => row).Build();

        var rendered = await RenderAsync(table);

        Assert.DoesNotContain("aria-sort=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("data-sort-dir=", rendered, StringComparison.Ordinal);
    }

    [HumansFact]
    public async Task GroupedTable_HeadingOnlyRow_RendersHeadingWithoutCells()
    {
        var table = TableModel.For(["open-row", "done-row"])
            .Column("Name", row => row)
            .GroupBy(row => row, headingCss: row => string.Equals(row, "done-row", StringComparison.Ordinal) ? "table-success" : null,
                headingOnly: row => string.Equals(row, "done-row", StringComparison.Ordinal))
            .Build();

        var rendered = await RenderAsync(table);

        Assert.Contains("<tr class=\"table-light\"", rendered, StringComparison.Ordinal);
        Assert.Contains("<tr class=\"table-success\"", rendered, StringComparison.Ordinal);
        Assert.Contains(">open-row</td>", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(">done-row</td>", rendered, StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync(ITableModel model)
    {
        var item = new RazorCompiledItemLoader().LoadItems(typeof(ITableModel).Assembly)
            .Single(i => string.Equals(i.Identifier, "/Views/Shared/_Table.cshtml", StringComparison.Ordinal));
        var page = (RazorPage<ITableModel>)Activator.CreateInstance(item.Type)!;
        item.Type.GetProperty("Html")!.SetValue(page, Substitute.For<IHtmlHelper<ITableModel>>());
        var localizer = Substitute.For<IStringLocalizer<SharedResource>>();
        localizer["Common_TableEmpty"].Returns(new LocalizedString("Common_TableEmpty", "Keine Daten zum Anzeigen."));
        localizer["Common_TableNoMatches"].Returns(new LocalizedString("Common_TableNoMatches",
            "Keine passenden Ergebnisse. Ändere oder entferne die Filter."));
        item.Type.GetProperty("Localizer")!.SetValue(page, localizer);
        page.HtmlEncoder = HtmlEncoder.Default;
        using var writer = new StringWriter();
        var data = new ViewDataDictionary<ITableModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model,
        };
        page.ViewContext = new ViewContext { Writer = writer, ViewData = data, HttpContext = new DefaultHttpContext() };
        page.ViewData = data;

        await page.ExecuteAsync();

        return writer.ToString();
    }
}
