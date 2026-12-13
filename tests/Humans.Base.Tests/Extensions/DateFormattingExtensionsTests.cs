using System.Globalization;
using AwesomeAssertions;
using Humans.Base.Extensions;
using NodaTime;

namespace Humans.Base.Tests.Extensions;

public sealed class DateFormattingExtensionsTests
{
    /// <summary>
    /// The one place date display is tested per culture; section tests assert their own dates in a single culture.
    /// </summary>
    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void DisplayDate_UiCulture_KeepsMachineFormats(string culture)
    {
        using var scope = new CultureScope(culture);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en");
        var ui = CultureInfo.CurrentUICulture;
        var pattern = ui.DateTimeFormat.ShortDatePattern;
        var dayFirst = pattern.IndexOf('d', StringComparison.Ordinal) < pattern.IndexOf('M', StringComparison.Ordinal);
        var localDate = new LocalDate(2026, 6, 5);
        var localDateTime = localDate.At(new LocalTime(12, 34, 56));
        var instant = Instant.FromUtc(2026, 6, 5, 10, 34, 56);
        var zone = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
        var month = ui.DateTimeFormat.AbbreviatedMonthGenitiveNames[5];
        var dayMonth = dayFirst ? $"5 {month}" : $"{month} 5";
        var fullDate = dayFirst ? $"{dayMonth} 2026" : $"{dayMonth}, 2026";
        var weekdayDate = $"{ui.DateTimeFormat.GetAbbreviatedDayName(DayOfWeek.Friday)} {dayMonth}";

        localDate.ToMonthDay().Should().Be(dayMonth);
        localDate.ToDate().Should().Be(fullDate);
        instant.ToDate(zone).Should().Be(fullDate);
        localDate.ToWeekdayDayMonth().Should().Be(weekdayDate);
        instant.ToWeekdayDayMonth(zone).Should().Be(weekdayDate);
        localDateTime.ToMonthDayTime().Should().Be($"{dayMonth} @ 12:34");
        instant.ToMonthDayTime(zone).Should().Be($"{dayMonth} @ 12:34");
        localDateTime.ToDateTime().Should().Be($"{fullDate} 12:34");
        instant.ToDateTime(zone).Should().Be($"{fullDate} 12:34");
        new YearMonth(2026, 6).ToMonthYear().Should().Be($"{ui.DateTimeFormat.GetAbbreviatedMonthName(6)} 2026");
        localDate.ToMonthAbbrev().Should().Be(ui.DateTimeFormat.GetAbbreviatedMonthName(6));
        localDate.ToMonthName().Should().Be(ui.DateTimeFormat.GetMonthName(6));
        localDateTime.ToTime().Should().Be("12:34");
        localDateTime.TimeOfDay.ToTime().Should().Be("12:34");
        instant.ToTime(zone).Should().Be("12:34");

        localDate.ToInvariantDate().Should().Be("2026-06-05");
        new YearMonth(2026, 6).ToInvariantYearMonth().Should().Be("2026-06");
        localDate.ToInvariantWeekdayAbbrev().Should().Be("Fri");
        localDate.ToInvariantDayMonthYear().Should().Be("05/06/2026");
        localDateTime.ToInvariantTimestamp().Should().Be("2026-06-05 12:34:56");
        localDateTime.TimeOfDay.ToInvariantTime().Should().Be("12:34");
        localDate.ToInvariantLongDate().Should().Be("5 June 2026");
        localDateTime.ToSepaDateTime().Should().Be("2026-06-05T12:34:56");
        localDateTime.ToFileTimestamp().Should().Be("2026-06-05-1234");
        DateFormattingExtensions.IcalBasicDateTimePattern.Format(localDateTime).Should().Be("20260605T123456");
        instant.ToIso8601().Should().Be("2026-06-05T10:34:56Z");
        DateFormattingExtensions.ParseInvariantTimestamp(instant.ToInvariantTimestamp()).Should().Be(instant);
        DateFormattingExtensions.ParseInvariantTimestamp("2026-06-05T10:34:56Z").Should().BeNull();
        CultureInfo.CurrentCulture.Name.Should().Be("en");
        CultureInfo.CurrentUICulture.Name.Should().Be(culture);
        60m.ToString("0.00", CultureInfo.CurrentCulture).Should().Be("60.00");
    }

    /// <summary>Pins both day/month orders: en is month-first, es day-first.</summary>
    [HumansTheory]
    [Xunit.InlineData(CultureCatalog.DefaultCultureCode, "Jun 5, 2026")]
    [Xunit.InlineData(CultureCatalog.CanonicalLegalCultureCode, "5 jun 2026")]
    public void DisplayDate_Culture_SetsOrder(string culture, string expected)
    {
        using var scope = new CultureScope(culture);

        new LocalDate(2026, 6, 5).ToDate().Should().Be(expected);
    }
}
