using System.Security.Claims;
using AwesomeAssertions;
using Humans.Calendar.Controllers;
using Humans.Calendar.Domain;
using Humans.Calendar.Data;
using Humans.Audit.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Humans.Calendar.Models;
using Humans.Calendar.Services;
using Humans.Calendar.Services.Dtos;
using Humans.Base;
using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Primitives;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Calendar.Tests.Controllers;

/// <summary>
/// The personal iCal feed card lives below the month grid on <c>/Calendar</c>. Covers what the
/// controller decides: asking for the token on first view, rotating it, and that both act on the
/// viewer's own id and nobody else's. The token's
/// own lifecycle is <see cref="CalendarFeedTokenService"/>'s and is tested there.
/// </summary>
public class CalendarControllerICalTests
{
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ICalendarFeedTokenService _feedTokens = Substitute.For<ICalendarFeedTokenService>();
    private readonly ICalendarQueries _calendarRead = Substitute.For<ICalendarQueries>();
    private readonly ICalendarService _calendar = Substitute.For<ICalendarService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly InMemorySession _session = new();
    private Instant _now = Instant.FromUtc(2026, 6, 1, 12, 0);

    private readonly Guid _viewer = Guid.NewGuid();

    public CalendarControllerICalTests()
    {
        StubViewer();
        _calendar.CancelOccurrenceAsync(Arg.Any<Guid>(), Arg.Any<Instant?>(), Arg.Any<Guid>(),
            Arg.Any<CancellationToken>(), Arg.Any<LocalDate?>()).Returns(true);
        _calendar.OverrideOccurrenceAsync(Arg.Any<Guid>(), Arg.Any<Instant?>(), Arg.Any<OverrideOccurrenceDto>(),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<LocalDate?>()).Returns(true);
        _calendarRead
            .GetOccurrencesInWindowAsync(
                Arg.Any<Instant>(), Arg.Any<Instant>(), Arg.Any<DateTimeZone>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<CalendarOccurrence>());
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Create_ResolvedAccount_GatesAuditActor(bool accountExists)
    {
        var survivor = Guid.NewGuid();
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>())
            .Returns(accountExists ? UserInfo.Create(new User { Id = survivor }, [], [], profile: null) : null);
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
            new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, _now, []));
        _calendar.CreateEventWithResultAsync(Arg.Any<CreateCalendarEventDto>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(new CalendarEvent { Id = id }));
        var form = new CalendarEventFormViewModel
        {
            Title = "Changed",
            OwningTeamId = teamId,
            StartDate = new LocalDate(2026, 6, 2),
            StartTime = new LocalTime(10, 0),
            EndDate = new LocalDate(2026, 6, 2),
            EndTime = new LocalTime(11, 0),
            TimeZoneId = "UTC",
        };
        var controller = CreateController();
        var ct = Xunit.TestContext.Current.CancellationToken;

        var result = await controller.Create(form, ct);

        if (!accountExists)
        {
            result.Should().BeOfType<NotFoundResult>();
            _calendar.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            await _calendar.Received(1).CreateEventWithResultAsync(Arg.Any<CreateCalendarEventDto>(), survivor, ct);
        }

        await _users.Received(1).GetUserInfoAsync(_viewer, ct);
    }

    [HumansTheory]
    [Xunit.InlineData("IsRecurring", null)]
    [Xunit.InlineData("IsRecurring", "not-a-bool")]
    [Xunit.InlineData("IsRecurring", "false")]
    [Xunit.InlineData("IsRecurring", "true")]
    [Xunit.InlineData("IsAllDay", null)]
    [Xunit.InlineData("IsAllDay", "not-a-bool")]
    [Xunit.InlineData("IsAllDay", "false")]
    [Xunit.InlineData("IsAllDay", "true")]
    public async Task Edit_MissingModeChoices_IsRefused(string fieldName, string? choice)
    {
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var start = Instant.FromUtc(2026, 6, 2, 10, 0);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Existing", null, null, null, teamId, start, start.Plus(Duration.FromHours(1)),
            IsAllDay: false, RecurrenceRule: "FREQ=WEEKLY", RecurrenceTimezone: "UTC", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
            new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, _now, []));
        _calendar.UpdateEventWithResultAsync(id, Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(new CalendarEvent { Id = id }));
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["Title"] = "Updated",
            ["OwningTeamId"] = teamId.ToString(),
            ["IsAllDay"] = "false",
            ["IsRecurring"] = "true",
            ["StartDate"] = "2026-06-02",
            // Seconds included: the browser's "HH:mm" needs the Shell's binder, which this harness doesn't register.
            ["StartTime"] = "10:00:00",
            ["EndDate"] = "2026-06-02",
            ["EndTime"] = "11:00:00",
            ["RecurrenceRule"] = "FREQ=WEEKLY",
            ["TimeZoneId"] = "UTC"
        };
        if (choice is not null) fields[fieldName] = choice;
        else fields.Remove(fieldName);
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var controller = CreateController();
        controller.HttpContext.RequestServices = services;
        controller.Url = Substitute.For<IUrlHelper>();
        var metadata = services.GetRequiredService<IModelMetadataProvider>()
            .GetMetadataForType(typeof(CalendarEventFormViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(CalendarEventFormViewModel)
        });
        var context = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(context);
        var form = (CalendarEventFormViewModel)context.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", form);
        var ct = Xunit.TestContext.Current.CancellationToken;

        var result = await controller.Edit(id, form, ct);
        var errors = string.Join("; ", controller.ModelState.Select(p =>
            $"{p.Key}: {p.Value!.ValidationState} {string.Join(", ", p.Value.Errors.Select(e => e.ErrorMessage))}"));

        if (choice is null || string.Equals(choice, "not-a-bool", StringComparison.Ordinal))
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(form);
            controller.ModelState.ContainsKey(fieldName).Should().BeTrue(errors);
            // A malformed required property reports both conversion failure and the missing bound value.
            controller.ModelState[fieldName]!.Errors.Should().HaveCount(choice is null ? 1 : 2);
            _calendar.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>(errors);
            var changingRecurrence = string.Equals(fieldName, nameof(form.IsRecurring), StringComparison.Ordinal);
            var expectedRule = changingRecurrence && string.Equals(choice, "false", StringComparison.Ordinal) ? null : "FREQ=WEEKLY";
            var expectedAllDay = !changingRecurrence && string.Equals(choice, "true", StringComparison.Ordinal);
            await _calendar.Received(1).UpdateEventWithResultAsync(id,
                Arg.Is<CreateCalendarEventDto>(d => d.RecurrenceRule == expectedRule && d.IsAllDay == expectedAllDay), _viewer, ct);
        }
    }

    [HumansTheory]
    [Xunit.InlineData(0, false, false, false)]
    [Xunit.InlineData(0, false, true, false)]
    [Xunit.InlineData(0, true, false, false)]
    [Xunit.InlineData(1, false, false, false)]
    [Xunit.InlineData(1, false, true, false)]
    [Xunit.InlineData(1, true, false, false)]
    [Xunit.InlineData(2, false, false, false)]
    [Xunit.InlineData(2, false, true, false)]
    [Xunit.InlineData(2, true, false, false)]
    [Xunit.InlineData(2, false, false, true)]
    public async Task TimedForms_NoZone_AreRefused(int action, bool allDay, bool postedZone, bool spoofAllDay)
    {
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var start = Instant.FromUtc(2026, 6, 2, 10, 0);
        var date = new LocalDate(2026, 6, 2);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Existing", null, null, null, teamId, allDay ? null : start, allDay ? null : start.Plus(Duration.FromHours(1)),
            IsAllDay: allDay, RecurrenceRule: allDay ? "FREQ=DAILY" : "FREQ=WEEKLY", RecurrenceTimezone: allDay ? null : "UTC", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
            new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, _now, []));
        _calendar.CreateEventWithResultAsync(Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(new CalendarEvent { Id = id }));
        _calendar.UpdateEventWithResultAsync(id, Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(new CalendarEvent { Id = id }));
        var fields = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        if (action != 2)
        {
            fields["Title"] = "Changed";
            fields["OwningTeamId"] = teamId.ToString();
            fields["IsAllDay"] = allDay.ToString();
            fields["IsRecurring"] = "true";
            fields["RecurrenceRule"] = allDay ? "FREQ=DAILY" : "FREQ=WEEKLY";
        }
        else if (spoofAllDay) fields["IsAllDay"] = "true";
        // The occurrence override keeps its own field names; the event form uses the shared calendar form's.
        var zoneField = action == 2 ? "RecurrenceTimezone" : "TimeZoneId";
        if (action == 2 && allDay)
        {
            fields["OverrideStartDateLocal"] = "2026-06-02";
            fields["OverrideEndDateLocal"] = "2026-06-02";
        }
        else if (action == 2)
        {
            fields["OverrideStartLocal"] = "2026-06-02T10:00:00";
            fields["OverrideEndLocal"] = "2026-06-02T11:00:00";
        }
        else
        {
            fields["StartDate"] = "2026-06-02";
            fields["EndDate"] = "2026-06-02";
            if (!allDay)
            {
                fields["StartTime"] = "10:00:00";
                fields["EndTime"] = "11:00:00";
            }
        }
        if (postedZone) fields[zoneField] = "UTC";
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var controller = CreateController();
        controller.HttpContext.RequestServices = services;
        controller.Url = Substitute.For<IUrlHelper>();
        var formType = action == 2 ? typeof(OccurrenceOverrideFormViewModel) : typeof(CalendarEventFormViewModel);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(formType);
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = formType
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, binding.ValidationState, "", binding.Result.Model!);
        var ct = Xunit.TestContext.Current.CancellationToken;

        var result = action switch
        {
            0 => await controller.Create((CalendarEventFormViewModel)binding.Result.Model!, ct),
            1 => await controller.Edit(id, (CalendarEventFormViewModel)binding.Result.Model!, ct),
            _ => await controller.EditOccurrence(id, allDay ? "2026-06-02" : "2026-06-02T10:00:00Z",
                (OccurrenceOverrideFormViewModel)binding.Result.Model!, ct)
        };

        if (!allDay && !postedZone)
        {
            _calendar.ReceivedCalls().Should().BeEmpty();
            result.Should().BeOfType<ViewResult>();
            controller.ModelState[zoneField]!.Errors.Should().ContainSingle();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            controller.ModelState.IsValid.Should().BeTrue();
            if (action == 2)
                await _calendar.Received(1).OverrideOccurrenceAsync(id, allDay ? null : start,
                    Arg.Is<OverrideOccurrenceDto>(dto => allDay
                        ? dto.OverrideStartDate == date && dto.OverrideStartUtc == null
                        : dto.OverrideStartUtc == start), _viewer, ct, allDay ? date : null);
            else
            {
                var expectedZone = allDay ? null : "UTC";
                if (action == 0)
                    await _calendar.Received(1).CreateEventWithResultAsync(Arg.Is<CreateCalendarEventDto>(dto =>
                        dto.IsAllDay == allDay && (allDay ? dto.StartDate == date : dto.StartUtc == start)
                        && string.Equals(dto.RecurrenceTimezone, expectedZone, StringComparison.Ordinal)), _viewer, ct);
                else
                    await _calendar.Received(1).UpdateEventWithResultAsync(id, Arg.Is<CreateCalendarEventDto>(dto =>
                        dto.IsAllDay == allDay && (allDay ? dto.StartDate == date : dto.StartUtc == start)
                        && string.Equals(dto.RecurrenceTimezone, expectedZone, StringComparison.Ordinal)), _viewer, ct);
            }
        }
    }

    [HumansTheory]
    [Xunit.InlineData("unknown")]
    [Xunit.InlineData("empty")]
    [Xunit.InlineData("valid")]
    [Xunit.InlineData("missing-event")]
    public async Task Edit_UnknownDestinationTeam_IsRefused(string scenario)
    {
        var id = Guid.NewGuid();
        var teamId = string.Equals(scenario, "empty", StringComparison.Ordinal) ? Guid.Empty : Guid.NewGuid();
        var originalTeamId = Guid.NewGuid();
        var start = Instant.FromUtc(2026, 6, 2, 10, 0);
        var missingEvent = string.Equals(scenario, "missing-event", StringComparison.Ordinal);
        var validTeam = string.Equals(scenario, "valid", StringComparison.Ordinal);
        if (!missingEvent)
            _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
                id, "Existing", null, null, null, originalTeamId, start, start.Plus(Duration.FromHours(1)),
                IsAllDay: false, RecurrenceRule: null, RecurrenceTimezone: null, RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        if (validTeam)
            _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
                new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                    false, false, false, false, _now, []));
        _calendar.UpdateEventWithResultAsync(id, Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(new CalendarEvent { Id = id }));
        var form = new CalendarEventFormViewModel
        {
            Title = "Updated",
            OwningTeamId = teamId,
            StartDate = new LocalDate(2026, 6, 2),
            StartTime = new LocalTime(10, 0),
            EndDate = new LocalDate(2026, 6, 2),
            EndTime = new LocalTime(11, 0),
            TimeZoneId = "UTC"
        };
        var ct = Xunit.TestContext.Current.CancellationToken;

        var result = await CreateController().Edit(id, form, ct);

        if (validTeam)
        {
            result.Should().BeOfType<RedirectToActionResult>();
            await _calendar.Received(1).UpdateEventWithResultAsync(id,
                Arg.Is<CreateCalendarEventDto>(d => d.OwningTeamId == teamId), _viewer, ct);
        }
        else
        {
            result.Should().BeOfType<NotFoundResult>();
            _calendar.ReceivedCalls().Should().BeEmpty();
        }
        if (missingEvent)
            await _teams.DidNotReceive().GetTeamAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData("explicit-max")]
    [Xunit.InlineData("implicit-max")]
    [Xunit.InlineData("valid")]
    public async Task AllDayOccurrenceForm_RequiresARepresentableEffectiveEnd(string scenario)
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var options = TestDbOptions.InMemory<CalendarDbContext>();
        var repository = new CalendarRepository(new TestDbContextFactory<CalendarDbContext>(options));
        var audit = Substitute.For<IAuditLogService>();
        var calendar = new CalendarService(repository, _teams, new FakeClock(_now), audit, NullLogger<CalendarService>.Instance, Substitute.For<IServiceScopeFactory>());
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        await repository.AddAsync(new CalendarEvent
        {
            Id = id,
            Title = "Daily",
            OwningTeamId = teamId,
            IsAllDay = true,
            StartDate = new LocalDate(2026, 6, 1),
            EndDateExclusive = new LocalDate(2026, 6, 2),
            RecurrenceRule = "FREQ=DAILY",
            CreatedByUserId = _viewer,
            CreatedAt = _now,
            UpdatedAt = _now
        }, ct);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Daily", null, null, null, teamId, null, null,
            IsAllDay: true, RecurrenceRule: "FREQ=DAILY", RecurrenceTimezone: null, RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        var implicitEnd = string.Equals(scenario, "implicit-max", StringComparison.Ordinal);
        var valid = string.Equals(scenario, "valid", StringComparison.Ordinal);
        var form = new OccurrenceOverrideFormViewModel
        {
            OverrideStartDateLocal = new DateTime(9999, 12, implicitEnd ? 31 : 30),
            OverrideEndDateLocal = implicitEnd ? null : new DateTime(9999, 12, valid ? 30 : 31),
            RecurrenceTimezone = "UTC"
        };
        var controller = CreateController(calendar);

        var result = await controller.EditOccurrence(id, "2026-06-02", form, ct);
        var saved = await repository.GetEventByIdAsync(id, ct);

        if (valid)
        {
            result.Should().BeOfType<RedirectToActionResult>();
            saved!.Exceptions.Should().ContainSingle().Which.OverrideEndDateExclusive
                .Should().Be(new LocalDate(9999, 12, 31));
            audit.ReceivedCalls().Should().ContainSingle();
        }
        else
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(form);
            controller.ModelState[string.Empty]!.Errors.Should().ContainSingle()
                .Which.ErrorMessage.Should().Be("Calendar_InvalidOccurrenceOverride");
            saved!.Exceptions.Should().BeEmpty();
            audit.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansTheory]
    [Xunit.InlineData(false, "blank")]
    [Xunit.InlineData(true, "blank")]
    [Xunit.InlineData(false, "last")]
    [Xunit.InlineData(true, "last")]
    [Xunit.InlineData(false, "valid")]
    [Xunit.InlineData(true, "valid")]
    public async Task AllDayForms_RequireARepresentableExclusiveEnd(bool edit, string endKind)
    {
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
            new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, _now, []));
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Existing", null, null, null, teamId, null, null,
            IsAllDay: true, RecurrenceRule: null, RecurrenceTimezone: null, RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        var saved = new CalendarEvent { Id = id, Title = "Last day", OwningTeamId = teamId, IsAllDay = true };
        _calendar.CreateEventWithResultAsync(Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(saved));
        _calendar.UpdateEventWithResultAsync(id, Arg.Any<CreateCalendarEventDto>(), _viewer, Arg.Any<CancellationToken>())
            .Returns(CalendarEventMutationResult.Success(saved));
        var form = new CalendarEventFormViewModel
        {
            Title = "Last day",
            OwningTeamId = teamId,
            IsAllDay = true,
            StartDate = new LocalDate(9999, 12, string.Equals(endKind, "blank", StringComparison.Ordinal) ? 31 : 30),
            EndDate = string.Equals(endKind, "blank", StringComparison.Ordinal) ? null
                : new LocalDate(9999, 12, string.Equals(endKind, "valid", StringComparison.Ordinal) ? 30 : 31)
        };
        var controller = CreateController();
        var ct = Xunit.TestContext.Current.CancellationToken;
        var result = edit ? await controller.Edit(id, form, ct) : await controller.Create(form, ct);

        if (string.Equals(endKind, "valid", StringComparison.Ordinal))
        {
            result.Should().BeOfType<RedirectToActionResult>();
            if (edit) await _calendar.Received(1).UpdateEventWithResultAsync(id,
                Arg.Is<CreateCalendarEventDto>(d => d.EndDateExclusive == new LocalDate(9999, 12, 31)), _viewer, ct);
            else await _calendar.Received(1).CreateEventWithResultAsync(
                Arg.Is<CreateCalendarEventDto>(d => d.EndDateExclusive == new LocalDate(9999, 12, 31)), _viewer, ct);
        }
        else
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(form);
            controller.ModelState[nameof(form.EndDate)]!.Errors.Should().ContainSingle()
                .Which.ErrorMessage.Should().Be("Calendar_InvalidAllDayEvent");
            _calendar.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansTheory]
    [Xunit.InlineData(2026, 0)]
    [Xunit.InlineData(2026, 13)]
    [Xunit.InlineData(int.MaxValue, 6)]
    [Xunit.InlineData(int.MinValue, 6)]
    [Xunit.InlineData(0, 6)]
    [Xunit.InlineData(9999, 12)]
    public async Task MonthPages_InvalidQuery_ReadsNothing(int year, int month)
    {
        var teamId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(
            new TeamInfo(teamId, "Team", null, "team", true, false, SystemTeamType.None,
                false, false, false, false, Instant.MinValue, []));
        var ct = Xunit.TestContext.Current.CancellationToken;

        (await CreateController().Index(year, month, null, ct)).Should().BeOfType<BadRequestResult>();
        (await CreateController().List(year, month, null, ct)).Should().BeOfType<BadRequestResult>();
        (await CreateController().Team(teamId, year, month, ct)).Should().BeOfType<BadRequestResult>();
        _calendarRead.ReceivedCalls().Should().BeEmpty();
        _feedTokens.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task MonthPages_BindingFailure_IsRejected()
    {
        var controller = CreateController();
        controller.ModelState.AddModelError("month", "Not a number.");

        (await controller.Index(null, null, null, Xunit.TestContext.Current.CancellationToken))
            .Should().BeOfType<BadRequestResult>();
        _calendarRead.ReceivedCalls().Should().BeEmpty();
        _feedTokens.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(1, 2)]
    [Xunit.InlineData(9999, 11)]
    public async Task MonthPages_RepresentableBoundaryMonths_RemainAvailable(int year, int month)
    {
        var result = await CreateController().Index(year, month, null, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<CalendarMonthViewModel>()
            .Which.Month.Should().Be(new YearMonth(year, month));
    }

    [HumansTheory]
    [Xunit.InlineData("binding")]
    [Xunit.InlineData("reversed")]
    [Xunit.InlineData("minimum")]
    [Xunit.InlineData("maximum")]
    public async Task Agenda_InvalidRange_RejectsBeforeReadingEvents(string failure)
    {
        var controller = CreateController();
        DateTime? from = new DateTime(2026, 6, 1);
        DateTime? to = new DateTime(2026, 6, 2);
        switch (failure)
        {
            case "binding":
                controller.ModelState.AddModelError("from", "Not a date.");
                from = null;
                break;
            case "reversed":
                to = from.Value.AddDays(-1);
                break;
            case "minimum":
                from = DateTime.MinValue;
                break;
            case "maximum":
                to = DateTime.MaxValue;
                break;
        }

        (await controller.Agenda(from, to, null, Xunit.TestContext.Current.CancellationToken))
            .Should().BeOfType<BadRequestResult>();
        _calendarRead.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(1, 1, 2)]
    [Xunit.InlineData(2026, 6, 1)]
    [Xunit.InlineData(9999, 12, 29)]
    public async Task Agenda_ValidSameDayRange_IncludesTheWholeDay(int year, int month, int day)
    {
        var date = new DateTime(year, month, day);
        var result = await CreateController().Agenda(date, date, null, Xunit.TestContext.Current.CancellationToken);
        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<CalendarAgendaViewModel>().Subject;
        var zone = DateTimeZoneProviders.Tzdb[model.ViewerTimezoneLabel];
        model.FromUtc.InZone(zone).Date.Should().Be(LocalDate.FromDateTime(date));
        model.ToUtc.InZone(zone).Date.Should().Be(LocalDate.FromDateTime(date.AddDays(1)));
    }

    [HumansTheory]
    [Xunit.InlineData("America/Los_Angeles", 6, true)]
    [Xunit.InlineData("Europe/Madrid", 6, false)]
    [Xunit.InlineData("Pacific/Auckland", 6, false)]
    [Xunit.InlineData("Europe/Madrid", 5, true)]
    public async Task Index_MixedSources_OrdersInBrowserZone(
        string timezone, int contributedDay, bool contributionFirst)
    {
        _session.SetString(DateTimeDisplayExtensions.SessionKey, timezone);
        var allDay = new CalendarOccurrence(Guid.NewGuid(), null, null, true, "All-day", null, null, null,
            "Team", false, null, new LocalDate(2026, 6, 6), new LocalDate(2026, 6, 7));
        var start = Instant.FromUtc(2026, 6, contributedDay, 0, 0);
        var contributed = new CalendarOccurrence(Guid.Empty, start, start.Plus(Duration.FromHours(1)), false,
            "Contributed", null, null, null, "", false, start, Source: "Workgroups");
        IReadOnlyList<CalendarOccurrence> unordered = contributionFirst ? [allDay, contributed] : [contributed, allDay];
        _calendarRead.GetOccurrencesInWindowAsync(Arg.Any<Instant>(), Arg.Any<Instant>(),
            Arg.Any<DateTimeZone>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(unordered);

        var model = await IndexModelAsync();

        model.ViewerTimezoneLabel.Should().Be(timezone);
        model.Occurrences.Select(o => o.Title).Should().Equal(contributionFirst
            ? ["Contributed", "All-day"] : ["All-day", "Contributed"]);
    }

    [HumansFact]
    public async Task Event_UnsortedResults_ShowsNextFive()
    {
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Recurring", null, null, null, teamId, _now, _now.Plus(Duration.FromHours(1)),
            false, "FREQ=DAILY", "UTC", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        var occurrences = Enumerable.Range(1, 6).Reverse().Select(day =>
        {
            var start = _now.Plus(Duration.FromDays(day));
            return new CalendarOccurrence(id, start, start.Plus(Duration.FromHours(1)), false,
                "Recurring", null, null, null, "Team", true, start);
        }).ToList();
        _calendarRead.GetOccurrencesInWindowAsync(Arg.Any<Instant>(), Arg.Any<Instant>(),
            Arg.Any<DateTimeZone>(), teamId, Arg.Any<CancellationToken>()).Returns(occurrences);

        var result = await CreateController().Event(id, Xunit.TestContext.Current.CancellationToken);
        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<CalendarEventViewModel>().Subject;

        model.UpcomingOccurrences.Select(o => o.OccurrenceStartUtc).Should()
            .Equal(Enumerable.Range(1, 5).Select(day => (Instant?)_now.Plus(Duration.FromDays(day))));
    }

    [HumansFact]
    public async Task Create_NewForm_DefaultsToBrowserZone()
    {
        _now = Instant.FromUtc(2026, 6, 1, 23, 0);
        _session.SetString(DateTimeDisplayExtensions.SessionKey, "Asia/Tokyo");
        var team = Guid.NewGuid();
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>
            {
                [team] = new(team, "Team", null, "team", true, false, SystemTeamType.None,
                    false, false, false, false, Instant.MinValue, [])
            });

        var result = await CreateController().Create((Guid?)null, Xunit.TestContext.Current.CancellationToken);

        var model = result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<CalendarEventFormViewModel>().Subject;
        model.StartDate.Should().Be(new LocalDate(2026, 6, 2));
        model.StartTime.Should().Be(new LocalTime(19, 0));
        model.EndDate.Should().Be(new LocalDate(2026, 6, 2));
        model.TimeZoneId.Should().Be("Asia/Tokyo");
    }

    [HumansFact]
    public async Task Edit_OneOffEvent_RendersInViewersZone()
    {
        _session.SetString(DateTimeDisplayExtensions.SessionKey, "Asia/Tokyo");
        var id = Guid.NewGuid();
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Talk", null, null, null, Guid.NewGuid(),
            Instant.FromUtc(2026, 6, 1, 10, 0), Instant.FromUtc(2026, 6, 1, 11, 0),
            IsAllDay: false, RecurrenceRule: null, RecurrenceTimezone: null, RecurrenceUntilUtc: null, _now, _now, Exceptions: []));

        var result = await CreateController().Edit(id, Xunit.TestContext.Current.CancellationToken);

        var model = result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<CalendarEventFormViewModel>().Subject;
        model.StartDate.Should().Be(new LocalDate(2026, 6, 1));
        model.StartTime.Should().Be(new LocalTime(19, 0));
        model.TimeZoneId.Should().Be("Asia/Tokyo");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task EditOccurrence_DistinguishesRefusalFromDependencyFault(bool dependencyFault)
    {
        var id = Guid.NewGuid();
        var original = Instant.FromUtc(2026, 6, 2, 17, 0);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Weekly", null, null, null, Guid.NewGuid(), original, original.Plus(Duration.FromHours(1)),
            IsAllDay: false, RecurrenceRule: "FREQ=WEEKLY", RecurrenceTimezone: "UTC", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));
        var failure = new InvalidOperationException("Private occurrence persistence diagnostic");
        _calendar.OverrideOccurrenceAsync(Arg.Any<Guid>(), Arg.Any<Instant?>(), Arg.Any<OverrideOccurrenceDto>(),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<LocalDate?>())
            .Returns(dependencyFault ? Task.FromException<bool>(failure) : Task.FromResult(false));
        var controller = CreateController();
        var form = new OccurrenceOverrideFormViewModel { OverrideTitle = "Changed", RecurrenceTimezone = "UTC" };

        if (dependencyFault)
        {
            var thrown = await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() =>
                controller.EditOccurrence(id, "2026-06-02T17:00:00Z", form, Xunit.TestContext.Current.CancellationToken));
            thrown.Should().BeSameAs(failure);
            controller.ModelState.IsValid.Should().BeTrue();
        }
        else
        {
            var result = await controller.EditOccurrence(id, "2026-06-02T17:00:00Z", form, Xunit.TestContext.Current.CancellationToken);
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(form);
            controller.ModelState[string.Empty]!.Errors.Single().ErrorMessage.Should().Be("Calendar_InvalidOccurrenceOverride");
        }
    }

    [HumansFact]
    public async Task EditOccurrence_OverrideTimes_UsePostedZone()
    {
        var id = Guid.NewGuid();
        var original = Instant.FromUtc(2026, 6, 2, 17, 0);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Weekly", null, null, null, Guid.NewGuid(), original, original.Plus(Duration.FromHours(1)),
            IsAllDay: false, RecurrenceRule: "FREQ=WEEKLY", RecurrenceTimezone: "Europe/Madrid", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));

        await CreateController().EditOccurrence(id, "2026-06-02T17:00:00Z", new OccurrenceOverrideFormViewModel
        {
            OverrideStartLocal = new DateTime(2026, 6, 3, 19, 0, 0),
            RecurrenceTimezone = "Asia/Tokyo",
        }, Xunit.TestContext.Current.CancellationToken);

        await _calendar.Received(1).OverrideOccurrenceAsync(id, original,
            Arg.Is<OverrideOccurrenceDto>(d => d.OverrideStartUtc == Instant.FromUtc(2026, 6, 3, 10, 0)),
            _viewer, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EditOccurrence_InvalidText_IsRejected()
    {
        using var cultureScope = new CultureScope("en");
        var registrations = new ServiceCollection().AddLogging().AddLocalization();
        registrations.AddControllers().AddDataAnnotationsLocalization(options =>
            options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
        using var services = registrations.BuildServiceProvider();
        var validator = services.GetRequiredService<IObjectModelValidator>();
        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();
        var id = Guid.NewGuid();
        var original = Instant.FromUtc(2026, 6, 2, 17, 0);
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Weekly", null, null, null, Guid.NewGuid(), original, original.Plus(Duration.FromHours(1)),
            IsAllDay: false, RecurrenceRule: "FREQ=WEEKLY", RecurrenceTimezone: "Europe/Madrid", RecurrenceUntilUtc: null, _now, _now, Exceptions: []));

        async Task AssertRejectedAsync(OccurrenceOverrideFormViewModel form, string field, string key, params object[] arguments)
        {
            var controller = CreateController();
            controller.HttpContext.RequestServices = services;
            controller.Url = Substitute.For<IUrlHelper>();
            validator.Validate(controller.ControllerContext, null, "", form);
            controller.ModelState.ContainsKey(field).Should().BeTrue();
            var expected = localizer[key, arguments];
            expected.ResourceNotFound.Should().BeFalse();
            controller.ModelState[field]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expected.Value);
            var result = await controller.EditOccurrence(id, "2026-06-02T17:00:00Z", form,
                Xunit.TestContext.Current.CancellationToken);
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(form);
        }

        await AssertRejectedAsync(new() { OverrideTitle = new string('x', 201) }, "OverrideTitle", "Validation_MaxLength", "", 200);
        await AssertRejectedAsync(new() { OverrideDescription = new string('x', 4001) }, "OverrideDescription", "Validation_MaxLength", "", 4000);
        await AssertRejectedAsync(new() { OverrideLocation = new string('x', 501) }, "OverrideLocation", "Validation_MaxLength", "", 500);
        await AssertRejectedAsync(new() { OverrideLocationUrl = "https://example.com/" + new string('x', 2000) }, "OverrideLocationUrl", "Validation_MaxLength", "", 2000);
        await AssertRejectedAsync(new() { OverrideLocationUrl = "invalid" }, "OverrideLocationUrl", "Validation_InvalidValue");
        await _calendar.DidNotReceive().OverrideOccurrenceAsync(Arg.Any<Guid>(), Arg.Any<Instant?>(),
            Arg.Any<OverrideOccurrenceDto>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<LocalDate?>());

        foreach (var form in new[]
        {
            new OccurrenceOverrideFormViewModel(),
            new OccurrenceOverrideFormViewModel
            {
                OverrideTitle = new string('x', 200), OverrideDescription = new string('x', 4000),
                OverrideLocation = new string('x', 500), OverrideLocationUrl = "https://example.com/" + new string('x', 2000 - "https://example.com/".Length),
            },
        })
        {
            var controller = CreateController();
            controller.HttpContext.RequestServices = services;
            controller.Url = Substitute.For<IUrlHelper>();
            validator.Validate(controller.ControllerContext, null, "", form);
            controller.ModelState.IsValid.Should().BeTrue();
            (await controller.EditOccurrence(id, "2026-06-02T17:00:00Z", form,
                Xunit.TestContext.Current.CancellationToken)).Should().BeOfType<RedirectToActionResult>();
        }
        await _calendar.Received(2).OverrideOccurrenceAsync(id, original,
            Arg.Any<OverrideOccurrenceDto>(), _viewer, Arg.Any<CancellationToken>());
    }

    public enum PersonalFeedAction { View, Create, Rotate }

    [HumansTheory]
    [Xunit.InlineData(UserState.Deleted, PersonalFeedAction.View)]
    [Xunit.InlineData(UserState.Merged, PersonalFeedAction.View)]
    [Xunit.InlineData(UserState.Deleted, PersonalFeedAction.Create)]
    [Xunit.InlineData(UserState.Merged, PersonalFeedAction.Create)]
    [Xunit.InlineData(UserState.Deleted, PersonalFeedAction.Rotate)]
    [Xunit.InlineData(UserState.Merged, PersonalFeedAction.Rotate)]
    public async Task PersonalFeed_TombstoneViewer_DoesNotAccessToken(UserState state, PersonalFeedAction action)
    {
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>()).Returns(UserInfo.Create(
            new User { Id = _viewer, State = state, PreferredLanguage = "en" }, [], [], null));
        _feedTokens.GetAsync(_viewer, Arg.Any<CancellationToken>()).Returns(Guid.NewGuid());

        if (action == PersonalFeedAction.View)
        {
            var model = await IndexModelAsync();
            model.ICalUrl.Should().BeNull();
            model.CanCreateICal.Should().BeFalse();
        }
        else
        {
            var controller = CreateController();
            var result = action == PersonalFeedAction.Create
                ? await controller.CreateIcal(Xunit.TestContext.Current.CancellationToken)
                : await controller.RegenerateIcal(Xunit.TestContext.Current.CancellationToken);
            result.Should().BeOfType<ChallengeResult>();
        }
        _feedTokens.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Index_ExistingToken_RendersFeedUrl()
    {
        StubViewer();
        var token = Guid.NewGuid();
        _feedTokens.GetAsync(_viewer, Arg.Any<CancellationToken>()).Returns(token);

        var model = await IndexModelAsync();

        model.ICalUrl.Should().EndWith($"/api/ical/{_viewer}/{token}.ics");
        model.CanCreateICal.Should().BeFalse();
        await _feedTokens.DidNotReceive().EnsureAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_NoToken_OffersCreateButton()
    {
        StubViewer();
        _feedTokens.GetAsync(_viewer, Arg.Any<CancellationToken>()).Returns((Guid?)null);

        var model = await IndexModelAsync();

        model.ICalUrl.Should().BeNull();
        model.CanCreateICal.Should().BeTrue();
        await _feedTokens.DidNotReceive().EnsureAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateIcal_Viewer_MintsOwnToken()
    {
        StubViewer();

        var result = await CreateController().CreateIcal(Xunit.TestContext.Current.CancellationToken);

        await _feedTokens.Received(1).EnsureAsync(_viewer, Arg.Any<CancellationToken>());
        result.Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(CalendarController.Index));
    }

    [HumansFact]
    public async Task CreateIcal_NoUserRow_IsChallenged()
    {
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>((UserInfo?)null));

        var result = await CreateController().CreateIcal(Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<ChallengeResult>();
        await _feedTokens.DidNotReceive().EnsureAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_ExistingToken_IsNotRotated()
    {
        StubViewer();
        _feedTokens.GetAsync(_viewer, Arg.Any<CancellationToken>()).Returns(Guid.NewGuid());

        await IndexModelAsync();

        await _feedTokens.DidNotReceive().RotateAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_NoUserRow_HasNoFeedCard()
    {
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>((UserInfo?)null));

        var model = await IndexModelAsync();

        model.ICalUrl.Should().BeNull();
        model.CanCreateICal.Should().BeFalse();
        await _feedTokens.DidNotReceive().GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _feedTokens.DidNotReceive().EnsureAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_MonthView_DoesNotLoadTeams()
    {
        StubViewer();
        _feedTokens.GetAsync(_viewer, Arg.Any<CancellationToken>()).Returns(Guid.NewGuid());

        await IndexModelAsync();

        await _teams.DidNotReceive().GetTeamsAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RegenerateIcal_Viewer_RotatesOwnToken()
    {
        StubViewer();

        var result = await CreateController().RegenerateIcal(Xunit.TestContext.Current.CancellationToken);

        await _feedTokens.Received(1).RotateAsync(_viewer, Arg.Any<CancellationToken>());
        result.Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(CalendarController.Index));
    }

    [HumansFact]
    public async Task RegenerateIcal_NoUserRow_IsChallenged()
    {
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>((UserInfo?)null));

        var result = await CreateController().RegenerateIcal(Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<ChallengeResult>();
        await _feedTokens.DidNotReceive().RotateAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    private void StubViewer() =>
        _users.GetUserInfoAsync(_viewer, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(
                new User { Id = _viewer, State = UserState.Active, PreferredLanguage = "en" },
                [], [], profile: null)));

    private async Task<CalendarMonthViewModel> IndexModelAsync()
    {
        var result = await CreateController()
            .Index(null, null, null, Xunit.TestContext.Current.CancellationToken);
        return result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<CalendarMonthViewModel>().Subject;
    }

    [HumansFact]
    public async Task EditOccurrence_ExistingTimedOverride_PreservesOtherEdits()
    {
        var id = Guid.NewGuid();
        var original = Instant.FromUtc(2026, 6, 2, 17, 0);
        var moved = Instant.FromUtc(2026, 6, 3, 18, 30);
        var exception = new CalendarEventExceptionInfo(Guid.NewGuid(), original, false,
            moved, moved.Plus(Duration.FromHours(2)), "Special meeting", "Bring notes", "Old venue", "https://meet.test/room");
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Weekly meeting", null, null, null, Guid.NewGuid(), original, original.Plus(Duration.FromHours(1)),
            false, "FREQ=WEEKLY", "Europe/Madrid", null, _now, _now, [exception]));
        _session.SetString(DateTimeDisplayExtensions.SessionKey, "Asia/Tokyo");

        var result = await CreateController().EditOccurrence(id, original.ToIso8601(), Xunit.TestContext.Current.CancellationToken);
        var form = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<OccurrenceOverrideFormViewModel>().Subject;
        form.OverrideLocation = "New venue";

        form.TryBuildOverride(DateTimeZoneProviders.Tzdb[form.RecurrenceTimezone], out var saved).Should().BeTrue();
        saved.Should().Be(new OverrideOccurrenceDto(moved, moved.Plus(Duration.FromHours(2)),
            "Special meeting", "Bring notes", "New venue", "https://meet.test/room"));
        form.OverrideStartLocal.Should().Be(new DateTime(2026, 6, 3, 20, 30, 0));
    }

    [HumansFact]
    public async Task EditOccurrence_ExistingAllDayOverride_PreservesOtherEdits()
    {
        var id = Guid.NewGuid();
        var original = new LocalDate(2026, 6, 2);
        var moved = new LocalDate(2026, 6, 4);
        var exception = new CalendarEventExceptionInfo(Guid.NewGuid(), null, false, null, null,
            "Extended workshop", null, "Old venue", null, original, moved, moved.PlusDays(3));
        _calendarRead.GetEventInfoAsync(id, Arg.Any<CancellationToken>()).Returns(new CalendarEventInfo(
            id, "Workshop", null, null, null, Guid.NewGuid(), null, null,
            true, "FREQ=WEEKLY", "Europe/Madrid", null, _now, _now, [exception], original, original.PlusDays(1)));

        var result = await CreateController().EditOccurrence(id, "2026-06-02", Xunit.TestContext.Current.CancellationToken);
        var form = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<OccurrenceOverrideFormViewModel>().Subject;
        form.OverrideLocation = "New venue";

        form.OverrideEndDateLocal.Should().Be(new DateTime(2026, 6, 6));
        form.TryBuildOverride(DateTimeZone.Utc, out var saved).Should().BeTrue();
        saved.Should().Be(new OverrideOccurrenceDto(null, null, "Extended workshop", null, "New venue", null,
            moved, moved.PlusDays(3)));
    }

    private CalendarController CreateController(ICalendarService? calendar = null)
    {
        var localizer = Substitute.For<IStringLocalizer<CalendarResource>>();
        localizer[Arg.Any<string>()].Returns(c => new LocalizedString((string)c[0], (string)c[0]));

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, _viewer.ToString())], "test")),
        };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("humans.test");
        http.Features.Set<ISessionFeature>(new TestSessionFeature(_session));

        return new CalendarController(
            _users,
            _feedTokens,
            _calendarRead,
            calendar ?? _calendar,
            _teams,
            new FakeClock(_now),
            FixedOrgTimeZone.Madrid,
            localizer,
            NullLogger<CalendarController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };
    }

    private sealed class InMemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

        public bool IsAvailable => true;
        public string Id => "calendar-test";
        public IEnumerable<string> Keys => _values.Keys;
        public void Clear() => _values.Clear();
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Remove(string key) => _values.Remove(key);
        public void Set(string key, byte[] value) => _values[key] = value;
        public bool TryGetValue(string key, out byte[] value) => _values.TryGetValue(key, out value!);
    }

    private sealed class TestSessionFeature(ISession session) : ISessionFeature
    {
        public ISession Session { get; set; } = session;
    }
}
