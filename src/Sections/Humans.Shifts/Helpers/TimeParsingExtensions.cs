using Humans.Base.Extensions;
using NodaTime;
using NodaTime.Text;

namespace Humans.Shifts.Helpers;

internal static class TimeParsingExtensions
{
    /// <summary>Parses "HH:mm" (or ISO with seconds) and keeps hours and minutes only.</summary>
    internal static bool TryParseInvariantLocalTime(this string value, out LocalTime localTime)
    {
        var parsed = DateFormattingExtensions.TimeOfDayPattern.Parse(value);
        if (!parsed.Success)
            parsed = LocalTimePattern.ExtendedIso.Parse(value);

        localTime = parsed.Success ? new LocalTime(parsed.Value.Hour, parsed.Value.Minute) : default;
        return parsed.Success;
    }
}
