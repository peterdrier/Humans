using System.Globalization;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Base.Models.Tables;
using Microsoft.AspNetCore.Html;
using NodaTime;

namespace Humans.Web.Tests.Models.Tables;

public class TableColumnTests
{
    private sealed class Row
    {
        public string? Name { get; init; }
        public decimal Amount { get; init; }
        public Instant? When { get; init; }
        public LocalDate Day { get; init; }
        public EmailOutboxStatus Status { get; init; }
        public bool Flag { get; init; }
    }

    private static string Render(IHtmlContent content)
    {
        using var writer = new StringWriter();
        content.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    private static TableColumn<Row> Col(CellFormat format, Func<Row, object?> value) =>
        new("H", format, value, template: null, new TableColumnOptions());

    [HumansFact]
    public void Text_Rendered_EncodesValue()
    {
        Render(Col(CellFormat.Text, r => r.Name).Cell(new Row { Name = "a<b" }))
            .Should().Contain("a").And.Contain("&lt;").And.Contain("b");
        Render(Col(CellFormat.Text, r => r.Name).Cell(new Row { Name = null }))
            .Should().Be("""<span class="text-muted">—</span>""");
    }

    [HumansFact]
    public void Currency_Rendered_UsesN2InvariantSort()
    {
        var col = Col(CellFormat.Currency, r => r.Amount);
        var row = new Row { Amount = 1234.5m };

        Render(col.Cell(row)).Should().Be(HtmlEncoder.Default.Encode(1234.5m.ToString("N2", CultureInfo.CurrentUICulture)));
        Render(col.Cell(row)).Should().NotContain("€").And.NotContain("$");
        col.SortValue(row).Should().Be("1234.5");
        col.SortType.Should().Be("number");
    }

    [HumansFact]
    public void Cells_DateOrNumeric_NeverWrap()
    {
        Col(CellFormat.Date, r => r.When).CellCssClass.Should().Be("text-nowrap");
        Col(CellFormat.Currency, r => r.Amount).CellCssClass.Should().Be("text-nowrap");
        Col(CellFormat.Text, r => r.Name).CellCssClass.Should().BeNull();
    }

    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void Numeric_Rendered_UsesUiCulture(string culture)
    {
        var ui = CultureInfo.GetCultureInfo(culture);
        var expectedCurrency = 1234.5m.ToString("N2", ui);
        var expectedNumber = 1234.5m.ToString("#,##0.##", ui);
        using var scope = new CultureScope(culture);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en");
        var row = new Row { Amount = 1234.5m };
        var currency = Col(CellFormat.Currency, r => r.Amount);
        var number = Col(CellFormat.Number, r => r.Amount);

        Render(currency.Cell(row)).Should().Be(HtmlEncoder.Default.Encode(expectedCurrency));
        Render(number.Cell(row)).Should().Be(HtmlEncoder.Default.Encode(expectedNumber));
        currency.SortValue(row).Should().Be("1234.5");
        number.SortValue(row).Should().Be("1234.5");
        CultureInfo.CurrentCulture.Name.Should().Be("en");
    }

    [HumansFact]
    public void Date_Rendered_UsesDisplayExtension()
    {
        var instant = Instant.FromUtc(2026, 6, 10, 12, 0);
        var col = Col(CellFormat.Date, r => r.When);
        var row = new Row { When = instant };

        Render(col.Cell(row)).Should().Be(HtmlEncoder.Default.Encode(instant.ToDate()));
        col.SortValue(row).Should().Be(instant.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        Render(col.Cell(new Row { When = null })).Should().Contain("—");
    }

    [HumansFact]
    public void Date_LocalDate_SortsChronologically()
    {
        var col = Col(CellFormat.Date, r => r.Day);
        var early = new Row { Day = new LocalDate(2026, 2, 1) };
        var late = new Row { Day = new LocalDate(2026, 10, 1) };

        Render(col.Cell(early)).Should().Be(HtmlEncoder.Default.Encode(early.Day.ToDate()));
        long.Parse(col.SortValue(early)!, CultureInfo.InvariantCulture)
            .Should().BeLessThan(long.Parse(col.SortValue(late)!, CultureInfo.InvariantCulture));
    }

    [HumansFact]
    public void EnumBadge_Rendered_UsesRegisteredBadge()
    {
        var col = Col(CellFormat.EnumBadge, r => r.Status);
        // A Base enum: section badge rows are registered by Section.Register, absent in a unit test.
        Render(col.Cell(new Row { Status = EmailOutboxStatus.Sent }))
            .Should().Be("""<span class="badge bg-success">Sent</span>""");
    }

    [HumansFact]
    public void EnumBadge_CustomLabel_EncodesText()
    {
        var column = new TableColumn<Row>("Status", CellFormat.Text, r => r.Status, template: null,
            new TableColumnOptions().EnumBadge(_ => "Enviado <correo>"));

        Render(column.Cell(new Row { Status = EmailOutboxStatus.Sent }))
            .Should().Be("""<span class="badge bg-success">Enviado &lt;correo&gt;</span>""");
    }

    [HumansTheory]
    [Xunit.InlineData("en", "Yes")]
    [Xunit.InlineData("es", "Sí")]
    public void BoolIcon_Culture_LocalizesAccessibleLabel(string culture, string yes)
    {
        using var scope = new CultureScope(culture);
        var col = Col(CellFormat.BoolIcon, r => r.Flag);
        Render(col.Cell(new Row { Flag = true })).Should().Contain($"aria-label=\"{HtmlEncoder.Default.Encode(yes)}\"");
        Render(col.Cell(new Row { Flag = false })).Should().Contain("text-muted");
    }

    [HumansFact]
    public void Template_Rendered_PassesTypedRow()
    {
        var col = new TableColumn<Row>("H", CellFormat.Template, value: null,
            template: r => new HtmlString($"<b>{r.Name}</b>"), new TableColumnOptions());
        Render(col.Cell(new Row { Name = "x" })).Should().Be("<b>x</b>");
        col.SortValue(new Row { Name = "x" }).Should().BeNull();
    }

    [HumansFact]
    public void Template_SortBy_SortsByValue()
    {
        var col = new TableColumn<Row>("H", CellFormat.Template, value: r => r.Amount,
            template: r => new HtmlString(string.Create(CultureInfo.InvariantCulture, $"<b>{r.Amount} €</b>")), new TableColumnOptions());
        col.SortValue(new Row { Amount = 12.5m }).Should().Be("12.5");
        col.SortType.Should().Be("auto");
    }
}
