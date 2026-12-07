using ClosedXML.Excel;
using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Users.Contracts;

namespace Humans.EarlyEntry.Models;

internal sealed record EarlyEntryRosterXlsx(byte[] Content, string ContentType, string FileName);

/// <summary>
/// The roster page as a workbook, for the people planning arrivals. Burner names only: a file travels beyond Humans, so
/// legal names stay on the page. Audited, since it still names people.
/// </summary>
internal sealed class EarlyEntryRosterXlsxBuilder(IAuditLogService audit, IUserService users)
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public async Task<EarlyEntryRosterXlsx> BuildAsync(EarlyEntryRosterPageVm page, Guid actorUserId)
    {
        using var workbook = new XLWorkbook();

        var arrivals = workbook.Worksheets.Add("Arrivals by day");
        WriteRow(arrivals, 1, "Date", "Weekday", "Arriving", "On site");
        for (var i = 0; i < page.Days.Count; i++)
        {
            var day = page.Days[i];
            WriteRow(arrivals, i + 2, day.Date.ToInvariantDate(), day.Date.ToInvariantWeekdayAbbrev(), day.Arriving, day.OnSite);
        }

        var people = await users.GetUserInfosAsync(page.Rows.Select(r => r.UserId));
        var roster = workbook.Worksheets.Add("Roster");
        WriteRow(roster, 1, "Enters", "Burner name", "Source(s)", "Multiple");
        for (var i = 0; i < page.Rows.Count; i++)
        {
            var row = page.Rows[i];
            var burnerName = people.TryGetValue(row.UserId, out var person) ? person.BurnerName : string.Empty;
            WriteRow(roster, i + 2, row.EarliestEntryDate.ToInvariantDate(), burnerName,
                string.Join(", ", row.Sources), row.HasMultiple ? "yes" : "");
        }

        foreach (var sheet in workbook.Worksheets)
        {
            sheet.Row(1).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(1);
            sheet.Columns().AdjustToContents();
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var range = $"{page.From?.ToInvariantDate() ?? "start"} to {page.To?.ToInvariantDate() ?? "end"}";
        await audit.LogAsync(EarlyEntryAuditActions.EarlyEntryRosterExported, "EarlyEntry", Guid.Empty,
            $"Early entry roster XLSX exported: {page.Rows.Count} people, range {range}", actorUserId);

        var suffix = page.IsFiltered ? $"-{page.From?.ToInvariantDate() ?? "start"}-to-{page.To?.ToInvariantDate() ?? "end"}" : "";
        return new EarlyEntryRosterXlsx(stream.ToArray(), XlsxContentType, $"early-entry{suffix}.xlsx");
    }

    private static void WriteRow(IXLWorksheet sheet, int row, params XLCellValue[] values)
    {
        for (var col = 0; col < values.Length; col++)
            sheet.Cell(row, col + 1).Value = values[col];
    }
}
