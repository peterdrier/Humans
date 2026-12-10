using Humans.Calendar.Services.Dtos;
using AwesomeAssertions;
using Humans.Calendar.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;

namespace Humans.Calendar.Tests.Services;

public sealed class CalendarOccurrenceExpanderTests
{
    [HumansFact]
    public void Expand_AllDayUntilAtDateLimit_KeepsStoredRule()
    {
        const string rule = "FREQ=DAILY;UNTIL=99991231";
        var info = BuildInfo(recurrenceRule: rule) with
        {
            IsAllDay = true,
            StartUtc = null,
            EndUtc = null,
            RecurrenceTimezone = null,
            StartDate = new LocalDate(2026, 6, 1),
            EndDateExclusive = new LocalDate(2026, 6, 3),
        };

        var results = CalendarOccurrenceExpander.Expand([info], Instant.FromUtc(2026, 6, 3, 0, 0),
            Instant.FromUtc(2026, 6, 5, 0, 0), new Dictionary<Guid, string>(), NullLogger.Instance,
            DateTimeZone.Utc);

        results.Select(o => o.StartDate).Should().Equal(
            new LocalDate(2026, 6, 2), new LocalDate(2026, 6, 3), new LocalDate(2026, 6, 4));
        info.RecurrenceRule.Should().Be(rule);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void RecurrenceBounds_DateUntilAtLimit_RemainConservativeWithoutOverflow(bool allDay)
    {
        const string rule = "FREQ=DAILY;UNTIL=99991231";
        var start = new LocalDate(2026, 6, 1);

        if (allDay)
            CalendarRecurrenceRules.ComputeRecurrenceUntilDate(rule, start, start.PlusDays(2))
                .Should().Be(LocalDate.MaxIsoValue);
        else
            CalendarRecurrenceRules.ComputeRecurrenceUntilUtc(rule, "Europe/Madrid",
                    Instant.FromUtc(2026, 6, 1, 10, 0), Instant.FromUtc(2026, 6, 1, 11, 0))
                .Should().Be(Instant.MaxValue);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void Expand_UsesInstantWindowAcrossTimezoneTransitions(bool autumnOverlap)
    {
        var start = autumnOverlap
            ? Instant.FromUtc(2026, 10, 24, 0, 30)
            : Instant.FromUtc(2026, 3, 28, 1, 30);
        var duration = autumnOverlap ? Duration.FromMinutes(30) : Duration.Zero;
        var expected = start.Plus(Duration.FromDays(1));
        var info = BuildInfo(start: start, end: start.Plus(duration), recurrenceRule: "FREQ=DAILY;COUNT=2")
            with
        {
            RecurrenceTimezone = "Europe/Madrid"
        };
        var from = expected.Minus(Duration.FromMinutes(autumnOverlap ? 30 : 15));
        var to = expected.Plus(Duration.FromMinutes(30));

        var occurrence = CalendarOccurrenceExpander.Expand([info], from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance).Should().ContainSingle().Subject;

        occurrence.OccurrenceStartUtc.Should().Be(expected);
        occurrence.OccurrenceEndUtc.Should().Be(expected.Plus(duration));
        CalendarOccurrenceExpander.Expand([info], expected.Minus(Duration.FromMinutes(1)), expected,
            new Dictionary<Guid, string>(), NullLogger.Instance).Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData("FREQ=DAILY;UNTIL=20260603T100000Z")]
    [Xunit.InlineData("FREQ=DAILY;UNTIL=20260603T100000")]
    public void WindowAfterUntil_KeepsFinalOccurrenceWhileItStillOverlaps(string rule)
    {
        var start = Instant.FromUtc(2026, 6, 1, 10, 0);
        var lastStart = Instant.FromUtc(2026, 6, 3, 10, 0);
        var info = BuildInfo(start: start, end: start.Plus(Duration.FromHours(3)), recurrenceRule: rule)
            with
        {
            RecurrenceUntilUtc = lastStart
        };
        var from = lastStart.Plus(Duration.FromHours(1));
        var to = lastStart.Plus(Duration.FromHours(4));

        var matched = CalendarOccurrenceExpander.FilterForWindow([info], from, to, null);
        var occurrence = CalendarOccurrenceExpander.Expand(matched, from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance).Should().ContainSingle().Subject;

        occurrence.OccurrenceStartUtc.Should().Be(lastStart);
        occurrence.OccurrenceEndUtc.Should().Be(lastStart.Plus(Duration.FromHours(3)));
        CalendarOccurrenceExpander.Expand(matched, lastStart.Plus(Duration.FromHours(3)), to,
            new Dictionary<Guid, string>(), NullLogger.Instance).Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData("99991231T235959Z")]
    [Xunit.InlineData("99991231T235959")]
    public void FilterForWindow_UntilNearInstantLimit_KeepsCurrentOccurrences(string until)
    {
        var start = Instant.FromUtc(2026, 6, 1, 10, 0);
        var info = BuildInfo(start: start, end: start.Plus(Duration.FromHours(2)),
                recurrenceRule: $"FREQ=DAILY;UNTIL={until}") with
        {
            RecurrenceTimezone = "Europe/Madrid",
            RecurrenceUntilUtc = until.EndsWith('Z')
                    ? Instant.FromUtc(9999, 12, 31, 23, 59, 59)
                    : new LocalDateTime(9999, 12, 31, 23, 59, 59)
                        .InZoneLeniently(DateTimeZoneProviders.Tzdb["Europe/Madrid"]).ToInstant()
        };
        var to = start.Plus(Duration.FromDays(1));

        var matched = CalendarOccurrenceExpander.FilterForWindow([info], start, to, null);
        var occurrence = CalendarOccurrenceExpander.Expand(matched, start, to,
            new Dictionary<Guid, string>(), NullLogger.Instance).Should().ContainSingle().Subject;

        occurrence.OccurrenceStartUtc.Should().Be(start);
        occurrence.OccurrenceEndUtc.Should().Be(start.Plus(Duration.FromHours(2)));
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void Expand_IncludesZeroDurationEventAtWindowStart(bool recurring)
    {
        var from = Instant.FromUtc(2026, 6, 1, 10, 0);
        var to = from.Plus(Duration.FromHours(1));
        var rule = recurring ? "FREQ=DAILY;COUNT=1" : null;
        var atStart = BuildInfo(start: from, end: from, recurrenceRule: rule);
        var before = from.Minus(Duration.FromMinutes(1));
        var events = new[]
        {
            atStart,
            BuildInfo(start: before, end: before, recurrenceRule: rule),
            BuildInfo(start: to, end: to, recurrenceRule: rule),
            BuildInfo(start: before, end: from, recurrenceRule: rule),
        };

        var results = CalendarOccurrenceExpander.Expand(events, from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance);

        results.Should().ContainSingle().Which.EventId.Should().Be(atStart.Id);
    }

    [HumansFact]
    public void Expand_DropsCancelledRecurringOccurrence()
    {
        var eventId = Guid.NewGuid();
        var cancelledStart = Instant.FromUtc(2026, 6, 2, 10, 0);
        var info = BuildInfo(
            id: eventId,
            start: Instant.FromUtc(2026, 6, 1, 10, 0),
            end: Instant.FromUtc(2026, 6, 1, 11, 0),
            recurrenceRule: "FREQ=DAILY;COUNT=3",
            exceptions:
            [
                new CalendarEventExceptionInfo(
                    Id: Guid.NewGuid(),
                    OriginalOccurrenceStartUtc: cancelledStart,
                    IsCancelled: true,
                    OverrideStartUtc: null,
                    OverrideEndUtc: null,
                    OverrideTitle: null,
                    OverrideDescription: null,
                    OverrideLocation: null,
                    OverrideLocationUrl: null),
            ]);

        var results = CalendarOccurrenceExpander.Expand(
            [info],
            Instant.FromUtc(2026, 6, 1, 0, 0),
            Instant.FromUtc(2026, 6, 4, 0, 0),
            new Dictionary<Guid, string>(),
            NullLogger.Instance);

        results.Select(x => x.OccurrenceStartUtc)
            .Should()
            .Equal(
                Instant.FromUtc(2026, 6, 1, 10, 0),
                Instant.FromUtc(2026, 6, 3, 10, 0));
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void Expand_IncludesOverrideMovedIntoWindow(bool nearDateBoundary)
    {
        var eventId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var originalStart = Instant.FromUtc(2026, 6, 1, 10, 0);
        var movedStart = nearDateBoundary ? Instant.FromUtc(1, 2, 1, 14, 0) : Instant.FromUtc(2026, 6, 5, 14, 0);
        var movedEnd = movedStart.Plus(Duration.FromHours(2));
        var from = movedStart.InUtc().Date.AtStartOfDayInZone(DateTimeZone.Utc).ToInstant();
        var info = BuildInfo(
            id: eventId,
            teamId: teamId,
            title: "Original",
            start: originalStart,
            end: originalStart.Plus(nearDateBoundary ? Duration.FromDays(60) : Duration.FromHours(1)),
            recurrenceRule: "FREQ=DAILY;COUNT=2",
            exceptions:
            [
                new CalendarEventExceptionInfo(
                    Id: Guid.NewGuid(),
                    OriginalOccurrenceStartUtc: originalStart,
                    IsCancelled: false,
                    OverrideStartUtc: movedStart,
                    OverrideEndUtc: movedEnd,
                    OverrideTitle: "Moved",
                    OverrideDescription: null,
                    OverrideLocation: null,
                    OverrideLocationUrl: null),
            ]);

        var results = CalendarOccurrenceExpander.Expand(
            [info],
            from,
            from.Plus(Duration.FromDays(1)),
            new Dictionary<Guid, string> { [teamId] = "Calendar Team" },
            NullLogger.Instance);

        var result = results.Should().ContainSingle().Subject;
        result.EventId.Should().Be(eventId);
        result.Title.Should().Be("Moved");
        result.OccurrenceStartUtc.Should().Be(movedStart);
        result.OccurrenceEndUtc.Should().Be(movedEnd);
        result.OriginalOccurrenceStartUtc.Should().Be(originalStart);
        result.OwningTeamName.Should().Be("Calendar Team");
    }

    [HumansFact]
    public void Expand_LegacyAllDayAcrossSpringForward_StaysOneDay()
    {
        var zone = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
        var day = new LocalDate(2026, 3, 28);
        var info = CalendarOccurrenceExpander.ToInfo(new Humans.Calendar.Domain.CalendarEvent
        {
            Id = Guid.NewGuid(),
            Title = "All day",
            IsAllDay = true,
            StartUtc = day.AtStartOfDayInZone(zone).ToInstant(),
            EndUtc = day.PlusDays(1).AtStartOfDayInZone(zone).ToInstant(),
            RecurrenceRule = "FREQ=DAILY;COUNT=5",
            RecurrenceTimezone = zone.Id,
        });
        var results = CalendarOccurrenceExpander.Expand([info],
            day.AtStartOfDayInZone(zone).ToInstant(),
            day.PlusDays(5).AtStartOfDayInZone(zone).ToInstant(),
            new Dictionary<Guid, string>(), NullLogger.Instance);

        results.Should().HaveCount(5);
        foreach (var occurrence in results)
            occurrence.EndLocalDate(zone)
                .Should().Be(occurrence.StartLocalDate(zone));
    }

    [HumansTheory]
    [Xunit.InlineData("FREQ=DAILY;UNTIL=20260602T230000Z", "FREQ=DAILY;UNTIL=20260603")]
    [Xunit.InlineData("freq=daily;until=20260602t230000z", "freq=daily;UNTIL=20260603")]
    [Xunit.InlineData("FREQ=DAILY;UNTIL=20260603t000000", "FREQ=DAILY;UNTIL=20260603")]
    [Xunit.InlineData("FREQ=DAILY;UNTIL= 20260602T230000Z ", "FREQ=DAILY;UNTIL=20260603")]
    [Xunit.InlineData("FREQ=DAILY;UNTIL= 20260603t000000 ", "FREQ=DAILY;UNTIL=20260603")]
    [Xunit.InlineData("FREQ=DAILY;UNTIL= 20260603 ", "FREQ=DAILY;UNTIL= 20260603 ")]
    public void Expand_LegacyAllDayUntil_AcceptsValidatedRuleValues(string rule, string projectedRule)
    {
        CalendarRecurrenceRules.RecurrenceRuleRefusal(rule).Should().BeNull();
        var zone = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
        var day = new LocalDate(2026, 6, 1);
        var info = CalendarOccurrenceExpander.ToInfo(new Humans.Calendar.Domain.CalendarEvent
        {
            Id = Guid.NewGuid(),
            Title = "All day",
            IsAllDay = true,
            StartUtc = day.AtStartOfDayInZone(zone).ToInstant(),
            EndUtc = day.PlusDays(1).AtStartOfDayInZone(zone).ToInstant(),
            RecurrenceRule = rule,
            RecurrenceTimezone = zone.Id,
        });

        info.RecurrenceRule.Should().Be(projectedRule);
        var results = CalendarOccurrenceExpander.Expand([info],
            day.AtStartOfDayInZone(zone).ToInstant(),
            day.PlusDays(5).AtStartOfDayInZone(zone).ToInstant(),
            new Dictionary<Guid, string>(), NullLogger.Instance);

        results.Should().HaveCount(3);
    }

    [HumansTheory]
    [Xunit.InlineData(3, 28)]
    [Xunit.InlineData(10, 24)]
    public void Expand_DateRecurrences_IgnoreViewerZone(int month, int day)
    {
        var first = new LocalDate(2026, month, day);
        var info = BuildInfo(recurrenceRule: "FREQ=DAILY;COUNT=5") with
        {
            IsAllDay = true,
            StartUtc = null,
            EndUtc = null,
            RecurrenceTimezone = null,
            StartDate = first,
            EndDateExclusive = first.PlusDays(2),
        };
        var madrid = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
        var results = CalendarOccurrenceExpander.Expand([info], first.AtStartOfDayInZone(madrid).ToInstant(),
            first.PlusDays(6).AtStartOfDayInZone(madrid).ToInstant(), new Dictionary<Guid, string>(), NullLogger.Instance);
        results.Should().HaveCount(5);
        for (var n = 0; n < results.Count; n++)
        {
            var occurrence = results[n];
            occurrence.StartDate.Should().Be(first.PlusDays(n));
            occurrence.EndDateExclusive.Should().Be(first.PlusDays(n + 2));
            occurrence.OccurrenceStartUtc.Should().BeNull();
            occurrence.OccurrenceEndUtc.Should().BeNull();
            occurrence.StartLocalDate(DateTimeZoneProviders.Tzdb["America/Los_Angeles"])
                .Should().Be(first.PlusDays(n));
        }
    }

    [HumansFact]
    public void Expand_DateUntil_IncludesLastDay()
    {
        var info = BuildInfo(recurrenceRule: "FREQ=DAILY;UNTIL=20260329") with
        {
            IsAllDay = true,
            StartUtc = null,
            EndUtc = null,
            RecurrenceTimezone = null,
            StartDate = new LocalDate(2026, 3, 28),
            EndDateExclusive = new LocalDate(2026, 3, 30),
        };
        var results = CalendarOccurrenceExpander.Expand([info], Instant.FromUtc(2026, 3, 30, 0, 0),
            Instant.FromUtc(2026, 3, 31, 0, 0), new Dictionary<Guid, string>(), NullLogger.Instance);
        var occurrence = results.Should().ContainSingle().Subject;
        occurrence.StartDate.Should().Be(new LocalDate(2026, 3, 29));
        occurrence.EndDateExclusive.Should().Be(new LocalDate(2026, 3, 31));
    }

    // The event form's recurrence picker emits this floating end-of-day UNTIL for timed events;
    // a date-only UNTIL would drop the last day's evening occurrence.
    [HumansFact]
    public void Expand_TimedFloatingEndOfDayUntil_IncludesLastDay()
    {
        const string rule = "FREQ=DAILY;UNTIL=20260605T235959";
        var start = Instant.FromUtc(2026, 6, 1, 20, 30); // 22:30 Madrid
        var info = BuildInfo(start: start, end: start.Plus(Duration.FromHours(1)), recurrenceRule: rule)
            with
        {
            RecurrenceTimezone = "Europe/Madrid"
        };
        var results = CalendarOccurrenceExpander.Expand([info], Instant.FromUtc(2026, 6, 1, 0, 0),
            Instant.FromUtc(2026, 6, 10, 0, 0), new Dictionary<Guid, string>(), NullLogger.Instance);
        results.Should().HaveCount(5);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void Expand_OverrideMovedBeforeSeries_SurvivesPrefilter(bool nearDateBoundary)
    {
        var date = new LocalDate(2026, 6, 10);
        var movedDate = nearDateBoundary ? new LocalDate(1, 2, 1) : new LocalDate(2026, 3, 29);
        var days = nearDateBoundary ? 60 : 2;
        var info = BuildInfo(recurrenceRule: "FREQ=DAILY;COUNT=2") with
        {
            IsAllDay = true,
            StartUtc = null,
            EndUtc = null,
            RecurrenceTimezone = null,
            StartDate = date,
            EndDateExclusive = date.PlusDays(days),
            RecurrenceUntilDate = date.PlusDays(days + 1),
            Exceptions =
            [
                new CalendarEventExceptionInfo(Guid.NewGuid(), null, false, null, null,
                    "Moved", null, null, null, date, movedDate)
            ],
        };
        var from = movedDate.AtStartOfDayInZone(DateTimeZone.Utc).ToInstant();
        var to = from.Plus(Duration.FromDays(1));
        var filtered = CalendarOccurrenceExpander.FilterForWindow([info], from, to, null);
        var result = CalendarOccurrenceExpander.Expand(filtered, from, to, new Dictionary<Guid, string>(), NullLogger.Instance)
            .Should().ContainSingle().Subject;
        result.StartDate.Should().Be(movedDate);
        result.EndDateExclusive.Should().Be(movedDate.PlusDays(days));
        result.OriginalOccurrenceDate.Should().Be(date);
        result.Title.Should().Be("Moved");
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public void Expand_ShortenedSeries_DoesNotResurrectRetitledOccurrence(bool allDay, bool unchangedStart)
    {
        var first = new LocalDate(2026, 9, 1);
        var firstInstant = Instant.FromUtc(2026, 9, 1, 10, 0);
        var removedInstant = Instant.FromUtc(2026, 9, 29, 10, 0);
        var info = BuildInfo(start: firstInstant, end: firstInstant.Plus(Duration.FromHours(1)),
                recurrenceRule: "FREQ=WEEKLY;COUNT=5") with
        {
            IsAllDay = allDay,
            StartUtc = allDay ? null : firstInstant,
            EndUtc = allDay ? null : firstInstant.Plus(Duration.FromHours(1)),
            StartDate = allDay ? first : null,
            EndDateExclusive = allDay ? first.PlusDays(1) : null,
            Exceptions =
                [
                    new CalendarEventExceptionInfo(Guid.NewGuid(), allDay ? null : removedInstant,
                        false, !allDay && unchangedStart ? removedInstant : null, null, "Edited title", null, null, null,
                        allDay ? first.PlusDays(28) : null, allDay && unchangedStart ? first.PlusDays(28) : null)
                ],
        };
        var from = Instant.FromUtc(2026, 8, 31, 0, 0);
        var to = Instant.FromUtc(2026, 10, 1, 0, 0);

        var before = CalendarOccurrenceExpander.Expand([info], from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance);
        before.Should().HaveCount(5);
        before.Last().Title.Should().Be("Edited title");

        var after = CalendarOccurrenceExpander.Expand([info with { RecurrenceRule = "FREQ=WEEKLY;COUNT=2" }],
            from, to, new Dictionary<Guid, string>(), NullLogger.Instance);

        after.Should().HaveCount(2);
        after.Should().OnlyContain(occurrence => occurrence.Title == info.Title);
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public void Expand_EndOnlyExtension_OverlapsWindowAfterOriginalDuration(bool allDay, bool unchangedStart)
    {
        var date = new LocalDate(2026, 9, 1);
        var start = Instant.FromUtc(2026, 9, 1, 10, 0);
        var extendedEnd = Instant.FromUtc(2026, 9, 3, 11, 0);
        var info = BuildInfo(start: start, end: start.Plus(Duration.FromHours(1)),
                recurrenceRule: "FREQ=WEEKLY;COUNT=2") with
        {
            IsAllDay = allDay,
            StartUtc = allDay ? null : start,
            EndUtc = allDay ? null : start.Plus(Duration.FromHours(1)),
            StartDate = allDay ? date : null,
            EndDateExclusive = allDay ? date.PlusDays(1) : null,
            Exceptions =
                [
                    new CalendarEventExceptionInfo(Guid.NewGuid(), allDay ? null : start,
                        false, !allDay && unchangedStart ? start : null, allDay ? null : extendedEnd, null, null, null, null,
                        allDay ? date : null, allDay && unchangedStart ? date : null, allDay ? date.PlusDays(3) : null)
                ],
        };

        var result = CalendarOccurrenceExpander.Expand([info], Instant.FromUtc(2026, 9, 3, 10, 0),
                Instant.FromUtc(2026, 9, 3, 12, 0), new Dictionary<Guid, string>(), NullLogger.Instance)
            .Should().ContainSingle().Subject;

        if (allDay)
        {
            result.StartDate.Should().Be(date);
            result.EndDateExclusive.Should().Be(date.PlusDays(3));
        }
        else
        {
            result.OccurrenceStartUtc.Should().Be(start);
            result.OccurrenceEndUtc.Should().Be(extendedEnd);
        }
    }

    [HumansTheory]
    [Xunit.InlineData(false, "FREQ=WEEKLY;COUNT=2", false)]
    [Xunit.InlineData(false, "FREQ=WEEKLY;COUNT=2", true)]
    [Xunit.InlineData(false, "FREQ=WEEKLY;UNTIL=20260908T100000Z", false)]
    [Xunit.InlineData(false, "FREQ=WEEKLY;UNTIL=20260908T100000Z", true)]
    [Xunit.InlineData(false, "FREQ=WEEKLY;BYDAY=WE;COUNT=5", false)]
    [Xunit.InlineData(false, "FREQ=WEEKLY;BYDAY=WE;COUNT=5", true)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;COUNT=2", false)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;COUNT=2", true)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;UNTIL=20260908", false)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;UNTIL=20260908", true)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;BYDAY=WE;COUNT=5", false)]
    [Xunit.InlineData(true, "FREQ=WEEKLY;BYDAY=WE;COUNT=5", true)]
    public void Expand_RecurrenceEdit_DropsEndExtensionsOfRemovedOccurrences(
        bool allDay, string changedRule, bool unchangedStart)
    {
        var firstDate = new LocalDate(2026, 9, 1);
        var first = Instant.FromUtc(2026, 9, 1, 10, 0);
        var removedDate = firstDate.PlusDays(28);
        var removed = first.Plus(Duration.FromDays(28));
        var info = BuildInfo(start: first, end: first.Plus(Duration.FromHours(1)),
                recurrenceRule: "FREQ=WEEKLY;COUNT=5") with
        {
            IsAllDay = allDay,
            StartUtc = allDay ? null : first,
            EndUtc = allDay ? null : first.Plus(Duration.FromHours(1)),
            StartDate = allDay ? firstDate : null,
            EndDateExclusive = allDay ? firstDate.PlusDays(1) : null,
            Exceptions =
                [
                    new CalendarEventExceptionInfo(Guid.NewGuid(), allDay ? null : removed,
                        false, !allDay && unchangedStart ? removed : null, allDay ? null : removed.Plus(Duration.FromDays(2)),
                        null, null, null, null, allDay ? removedDate : null,
                        allDay && unchangedStart ? removedDate : null, allDay ? removedDate.PlusDays(2) : null)
                ],
        };
        var from = Instant.FromUtc(2026, 8, 31, 0, 0);
        var to = Instant.FromUtc(2026, 10, 2, 0, 0);

        var before = CalendarOccurrenceExpander.Expand([info], from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance);
        before.Should().ContainSingle(o => allDay
            ? o.OriginalOccurrenceDate == removedDate : o.OriginalOccurrenceStartUtc == removed);

        var changed = info with { RecurrenceRule = changedRule };
        var expected = CalendarOccurrenceExpander.Expand([changed with { Exceptions = [] }], from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance);
        expected.Should().NotContain(o => allDay
            ? o.OriginalOccurrenceDate == removedDate : o.OriginalOccurrenceStartUtc == removed);

        var after = CalendarOccurrenceExpander.Expand([changed], from, to,
            new Dictionary<Guid, string>(), NullLogger.Instance);

        after.Should().BeEquivalentTo(expected);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public void Expand_RemovedOccurrenceWithMovedStart_SurvivesOutsideSeriesWindow(bool allDay)
    {
        var firstDate = new LocalDate(2026, 9, 1);
        var first = Instant.FromUtc(2026, 9, 1, 10, 0);
        var removedDate = firstDate.PlusDays(28);
        var removed = first.Plus(Duration.FromDays(28));
        var movedDate = new LocalDate(2026, 10, 5);
        var moved = Instant.FromUtc(2026, 10, 5, 10, 0);
        var info = BuildInfo(start: first, end: first.Plus(Duration.FromHours(1)),
                recurrenceRule: "FREQ=WEEKLY;COUNT=2") with
        {
            IsAllDay = allDay,
            StartUtc = allDay ? null : first,
            EndUtc = allDay ? null : first.Plus(Duration.FromHours(1)),
            StartDate = allDay ? firstDate : null,
            EndDateExclusive = allDay ? firstDate.PlusDays(1) : null,
            Exceptions =
                [
                    new CalendarEventExceptionInfo(Guid.NewGuid(), allDay ? null : removed,
                        false, allDay ? null : moved, null, null, null, null, null,
                        allDay ? removedDate : null, allDay ? movedDate : null)
                ],
        };

        var result = CalendarOccurrenceExpander.Expand([info], Instant.FromUtc(2026, 10, 5, 0, 0),
                Instant.FromUtc(2026, 10, 7, 0, 0), new Dictionary<Guid, string>(), NullLogger.Instance)
            .Should().ContainSingle().Subject;

        if (allDay)
        {
            result.StartDate.Should().Be(movedDate);
            result.EndDateExclusive.Should().Be(movedDate.PlusDays(1));
            result.OriginalOccurrenceDate.Should().Be(removedDate);
        }
        else
        {
            result.OccurrenceStartUtc.Should().Be(moved);
            result.OccurrenceEndUtc.Should().Be(moved.Plus(Duration.FromHours(1)));
            result.OriginalOccurrenceStartUtc.Should().Be(removed);
        }
    }

    private static CalendarEventInfo BuildInfo(
        Guid? id = null,
        Guid? teamId = null,
        string title = "Test event",
        Instant? start = null,
        Instant? end = null,
        string? recurrenceRule = null,
        IReadOnlyList<CalendarEventExceptionInfo>? exceptions = null) =>
        new(
            Id: id ?? Guid.NewGuid(),
            Title: title,
            Description: null,
            Location: null,
            LocationUrl: null,
            OwningTeamId: teamId ?? Guid.NewGuid(),
            StartUtc: start ?? Instant.FromUtc(2026, 6, 1, 10, 0),
            EndUtc: end ?? Instant.FromUtc(2026, 6, 1, 11, 0),
            IsAllDay: false,
            RecurrenceRule: recurrenceRule,
            RecurrenceTimezone: recurrenceRule is null ? null : "UTC",
            RecurrenceUntilUtc: null,
            CreatedAt: Instant.FromUtc(2026, 5, 1, 0, 0),
            UpdatedAt: Instant.FromUtc(2026, 5, 1, 0, 0),
            Exceptions: exceptions ?? []);
}
