using NodaTime;

namespace Humans.Base.Extensions;

public static class DateTimeDisplayExtensions
{
    /// <summary>
    /// Session key holding the browser-reported IANA timezone. Written by
    /// <c>TimezoneApiController</c>; read by every display overload below. Lives here
    /// rather than on the controller so the display layer does not reference Shell.
    /// </summary>
    public const string SessionKey = "UserTimeZone";

    private static IHttpContextAccessor? _httpContextAccessor;

    public static void Initialize(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private static DateTimeZone GetCurrentUserTimeZone() =>
        _httpContextAccessor?.HttpContext?.Session.GetUserTimeZone() ?? DateTimeZone.Utc;

    /// <summary>Use the session time zone, then the event default, then UTC.</summary>
    public static DateTimeZone GetUserTimeZone(this ISession session, string? eventTimeZoneId = null)
    {
        var sessionTz = session.GetString(SessionKey);
        if (!string.IsNullOrEmpty(sessionTz))
        {
            var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(sessionTz);
            if (zone is not null) return zone;
        }

        if (!string.IsNullOrEmpty(eventTimeZoneId))
        {
            var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(eventTimeZoneId);
            if (zone is not null) return zone;
        }

        return DateTimeZone.Utc;
    }

    public static string ToTime(this Instant value) => value.ToTime(GetCurrentUserTimeZone());
    public static string? ToTime(this Instant? value) => value?.ToTime();

    public static string ToMonthDayTime(this Instant value) => value.ToMonthDayTime(GetCurrentUserTimeZone());
    public static string? ToMonthDayTime(this Instant? value) => value?.ToMonthDayTime();

    public static string ToWeekdayDayMonth(this Instant value) => value.ToWeekdayDayMonth(GetCurrentUserTimeZone());
    public static string? ToWeekdayDayMonth(this Instant? value) => value?.ToWeekdayDayMonth();

    public static string ToDate(this Instant value) => value.ToDate(GetCurrentUserTimeZone());
    public static string? ToDate(this Instant? value) => value?.ToDate();

    public static string ToDateTime(this Instant value) => value.ToDateTime(GetCurrentUserTimeZone());
    public static string? ToDateTime(this Instant? value) => value?.ToDateTime();

    public static string ToMonthYear(this Instant value) =>
        value.InZone(GetCurrentUserTimeZone()).Date.ToYearMonth().ToMonthYear();
    public static string? ToMonthYear(this Instant? value) => value?.ToMonthYear();
}
