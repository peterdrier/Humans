---
name: NodaTime for all dates/times; server-side always UTC
description: Fields, properties, parameters and returns use NodaTime, never DateTime/DateTimeOffset/DateOnly/TimeOnly (HUM0048); a library's DateTime is converted at the edge.
---

**Store and expose NodaTime.** A field, property, parameter or return type is `Instant`, `LocalDate`,
`LocalDateTime`, `LocalTime` or `YearMonth`, never `DateTime`, `DateTimeOffset`, `DateOnly` or `TimeOnly`.
View models and the shared format helpers (`DateFormattingExtensions`, `DateTimeDisplayExtensions`) included.
HUM0048 enforces it, with no baseline.

**Where a library needs the BCL type, convert at the edge.** Allowed:
- a local, converted on the spot (`Instant.FromDateTimeOffset(ex.Reset)`);
- a member implementing or overriding a library member outside Humans (OpenIddict stores, `JsonConverter<DateTime>`);
- an expression-bodied member whose body converts to or from NodaTime, e.g.
  `public DateTime StartsAtUtc => StartsAt.ToDateTimeUtc();`.

A JSON wire record reads dates with `[NodaTimeDefaultJsonConverter]` (NodaTime.Serialization.SystemTextJson).
MVC JSON has no NodaTime converter, so an API response hands out `.ToIso8601()` or `.ToDateTimeUtc()`.

**Server-side is UTC.** Current time is `IClock`/`SystemClock.Instance.GetCurrentInstant()`; stored and compared
values are `Instant`. Local dates and times (`LocalDate`, `LocalDateTime`) are for things that are local by nature,
like an event's wall-clock start in the event's zone (`Event:TimeZoneId`). Convert to the member's zone only to display.

**Why:** one time model means no `DateTimeKind` guessing, no double conversions, and the zone is always explicit.

**Related:** [`datetime-format-single-home`](../architecture/datetime-format-single-home.md).

**Kept (not derivable, no analyzer):** HUM0048 covers member types only; the clock, UTC and JSON-converter guidance isn't enforced.
