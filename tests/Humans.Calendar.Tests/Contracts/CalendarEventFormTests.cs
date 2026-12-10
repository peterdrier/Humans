using AwesomeAssertions;
using Humans.Calendar.Contracts;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Calendar.Tests.Contracts;

/// <summary>The shared form's one conversion between posted local fields and stored times.</summary>
public sealed class CalendarEventFormTests
{
    private static readonly IStringLocalizer<CalendarResource> Localizer = CreateLocalizer();

    [HumansFact]
    public void Resolve_TimedFields_UseChosenZone()
    {
        var form = Timed("Europe/Madrid", new LocalTime(19, 0), new LocalTime(20, 0));

        var times = CalendarEventForm.Resolve(form, new ModelStateDictionary(), Localizer);

        // June in Madrid is UTC+2.
        times!.Start.Should().Be(Instant.FromUtc(2026, 6, 2, 17, 0));
        times.End.Should().Be(Instant.FromUtc(2026, 6, 2, 18, 0));
    }

    [HumansFact]
    public void SetTimed_ThenResolve_RoundTrips()
    {
        var zone = DateTimeZoneProviders.Tzdb["America/New_York"];
        var start = Instant.FromUtc(2026, 11, 3, 23, 30);
        var form = new Form();

        CalendarEventForm.SetTimed(form, start, start + Duration.FromHours(1), zone);
        var times = CalendarEventForm.Resolve(form, new ModelStateDictionary(), Localizer);

        times!.Start.Should().Be(start);
        times.End.Should().Be(start + Duration.FromHours(1));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolve_TimedFieldsOutOfRange_AreErrors(bool endOnly)
    {
        var form = Timed("America/Los_Angeles", new LocalTime(23, 0), new LocalTime(23, 30));
        if (!endOnly) form.StartDate = LocalDate.MaxIsoValue;
        form.EndDate = LocalDate.MaxIsoValue;
        var state = new ModelStateDictionary();

        CalendarEventForm.Resolve(form, state, Localizer).Should().BeNull();

        state[string.Empty]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Calendar_InvalidTimedEvent");
    }

    [HumansFact]
    public void Resolve_EndBeforeStart_IsFieldError()
    {
        var form = Timed("UTC", new LocalTime(11, 0), new LocalTime(10, 0));
        var modelState = new ModelStateDictionary();

        CalendarEventForm.Resolve(form, modelState, Localizer).Should().BeNull();

        modelState[nameof(ICalendarEventForm.EndTime)]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Calendar_EndBeforeStart");
    }

    [HumansFact]
    public void Resolve_AllDayUnsupported_IsIgnored()
    {
        var form = Timed("UTC", new LocalTime(10, 0), new LocalTime(11, 0));
        form.IsAllDay = true;
        form.AllDay = false;

        var times = CalendarEventForm.Resolve(form, new ModelStateDictionary(), Localizer);

        times!.Start.Should().Be(Instant.FromUtc(2026, 6, 2, 10, 0));
        times.StartDate.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(true, "FREQ=WEEKLY", "UTC")]
    [InlineData(false, null, null)]
    public void Resolve_RecurrenceUnsupported_IsIgnored(bool supported, string? rule, string? zone)
    {
        var form = Timed("UTC", new LocalTime(10, 0), new LocalTime(11, 0));
        form.Recurrence = supported;
        form.IsRecurring = true;
        form.RecurrenceRule = "FREQ=WEEKLY";

        var times = CalendarEventForm.Resolve(form, new ModelStateDictionary(), Localizer);

        times!.RecurrenceRule.Should().Be(rule);
        times.RecurrenceTimezone.Should().Be(zone);
    }

    [HumansFact]
    public void Resolve_InvalidRule_IsFieldError()
    {
        var form = Timed("UTC", new LocalTime(10, 0), new LocalTime(11, 0));
        form.IsRecurring = true;
        form.RecurrenceRule = "FREQ=FORTNIGHTLY";
        var modelState = new ModelStateDictionary();

        CalendarEventForm.Resolve(form, modelState, Localizer).Should().BeNull();

        modelState[nameof(ICalendarEventForm.RecurrenceRule)]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Calendar_InvalidTimedRecurrence");
    }

    private static Form Timed(string zone, LocalTime start, LocalTime end) =>
        new()
        {
            StartDate = new LocalDate(2026, 6, 2),
            StartTime = start,
            EndDate = new LocalDate(2026, 6, 2),
            EndTime = end,
            TimeZoneId = zone,
        };

    private static IStringLocalizer<CalendarResource> CreateLocalizer()
    {
        var localizer = Substitute.For<IStringLocalizer<CalendarResource>>();
        localizer[Arg.Any<string>()].Returns(c => new LocalizedString((string)c[0], (string)c[0]));
        return localizer;
    }

    private sealed class Form : ICalendarEventForm
    {
        public string Title { get; set; } = "Sync";
        public string? Description { get; set; }
        public string? Location { get; set; }
        public string? LocationUrl { get; set; }
        public bool IsAllDay { get; set; }
        public LocalDate? StartDate { get; set; }
        public LocalTime? StartTime { get; set; }
        public LocalDate? EndDate { get; set; }
        public LocalTime? EndTime { get; set; }
        public string TimeZoneId { get; set; } = "UTC";
        public bool IsRecurring { get; set; }
        public string? RecurrenceRule { get; set; }
        public bool AllDay { get; set; } = true;
        public bool Recurrence { get; set; } = true;
        public bool SupportsAllDay => AllDay;
        public bool SupportsRecurrence => Recurrence;
    }
}
