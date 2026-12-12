using Microsoft.Extensions.DependencyInjection;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Calendar.Data;
using Humans.Calendar.Domain;
using Humans.Calendar.Services;
using Humans.Calendar.Services.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Calendar.Tests.Services;

/// <summary>
/// "The Board can see what happened": each mutation writes one entry. Event-level entries carry the
/// owning team as <c>relatedEntityId</c>, which team-scoped audit filtering needs; per-occurrence
/// ones deliberately do not.
/// </summary>
public class CalendarServiceAuditTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 5, 15, 12, 0);
    private readonly ICalendarRepository _repo = Substitute.For<ICalendarRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly FakeCurrentUserContext _caller = new FakeCurrentUserContext().AsUser(Guid.NewGuid());

    public CalendarServiceAuditTests()
    {
        _repo.UpsertExceptionAsync(Arg.Any<Guid>(), Arg.Any<Instant?>(), Arg.Any<Guid>(), Arg.Any<Instant>(),
            Arg.Any<Action<CalendarEventException>>(), Arg.Any<CancellationToken>(), Arg.Any<LocalDate?>())
            .Returns((string?)null);
    }

    private CalendarService CreateSut() => new(
        _repo,
        CalendarServiceValidationTests.ActiveTeams(),
        new FakeClock(Now),
        _audit,
        _caller,
        NullLogger<CalendarService>.Instance, Substitute.For<IServiceScopeFactory>());

    [HumansFact]
    public async Task Writes_NoSignedInCaller_AreDenied()
    {
        _caller.AsSystem("job");
        var sut = CreateSut();

        await FluentActions.Awaiting(() => sut.DeleteEventAsync(Guid.NewGuid())).Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => sut.CancelOccurrenceAsync(Guid.NewGuid(), Now)).Should().ThrowAsync<AccessDeniedException>();
        _caller.AsNobody();
        await FluentActions.Awaiting(() => sut.DeleteEventAsync(Guid.NewGuid())).Should().ThrowAsync<AccessDeniedException>();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateEventWithResultAsync_Created_AuditsOwningTeam()
    {
        var teamId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        var sut = CreateSut();

        var result = await sut.CreateEventWithResultAsync(
            new CreateCalendarEventDto(
                "Planning", null, null, null, teamId,
                Instant.FromUtc(2026, 6, 1, 10, 0), Instant.FromUtc(2026, 6, 1, 11, 0),
                false, null, null));

        result.Succeeded.Should().BeTrue(result.ErrorMessage);
        await _audit.Received(1).LogAsync(
            CalendarAuditActions.CalendarEventCreated, CalendarAuditSubjectTypes.CalendarEvent, result.Event!.Id,
            Arg.Any<string>(), actor,
            teamId, CalendarAuditSubjectTypes.Team);
    }

    // The team the entry names is the one the update *sets*, which is what keeps a moved
    // event auditable under its new team rather than its old.
    [HumansFact]
    public async Task UpdateEventWithResultAsync_Updated_AuditsOwningTeam()
    {
        var id = Guid.NewGuid();
        var newTeamId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        _repo.UpdateAsync(id, Arg.Any<Action<CalendarEvent>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<Action<CalendarEvent>>()(new CalendarEvent
                {
                    Id = id,
                    CreatedByUserId = actor,
                    CreatedAt = Now,
                });
                return true;
            });

        var result = await CreateSut().UpdateEventWithResultAsync(
            id,
            new CreateCalendarEventDto(
                "Planning moved", null, null, null, newTeamId,
                Instant.FromUtc(2026, 6, 1, 10, 0), Instant.FromUtc(2026, 6, 1, 11, 0),
                false, null, null));

        result.Succeeded.Should().BeTrue(result.ErrorMessage);
        await _audit.Received(1).LogAsync(
            CalendarAuditActions.CalendarEventUpdated, CalendarAuditSubjectTypes.CalendarEvent, id,
            Arg.Any<string>(), actor,
            newTeamId, CalendarAuditSubjectTypes.Team);
    }

    [HumansFact]
    public async Task DeleteEventAsync_Deleted_AuditsOwningTeam()
    {
        var id = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        _repo.SoftDeleteAsync(id, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns((teamId, "Planning"));

        await CreateSut().DeleteEventAsync(id);

        await _audit.Received(1).LogAsync(
            CalendarAuditActions.CalendarEventDeleted, CalendarAuditSubjectTypes.CalendarEvent, id,
            Arg.Any<string>(), actor,
            teamId, CalendarAuditSubjectTypes.Team);
    }

    [HumansFact]
    public async Task DeleteEventAsync_WritesNothing_WhenTheEventWasAlreadyGone()
    {
        _repo.SoftDeleteAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(((Guid, string)?)null);

        await CreateSut().DeleteEventAsync(
            Guid.NewGuid());

        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CancelOccurrenceAsync_WritesOneAuditEntry_WithNoRelatedTeam()
    {
        var eventId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        _repo.GetEventByIdAsync(eventId, Arg.Any<CancellationToken>()).Returns(new CalendarEvent
        {
            Id = eventId,
            StartUtc = Instant.FromUtc(2026, 6, 8, 10, 0),
            RecurrenceRule = "FREQ=DAILY",
            RecurrenceTimezone = "UTC",
        });

        await CreateSut().CancelOccurrenceAsync(
            eventId, Instant.FromUtc(2026, 6, 8, 10, 0));

        await _audit.Received(1).LogAsync(
            CalendarAuditActions.CalendarOccurrenceCancelled, CalendarAuditSubjectTypes.CalendarEvent, eventId,
            Arg.Any<string>(), actor);
    }

    [HumansFact]
    public async Task OverrideOccurrenceAsync_WritesOneAuditEntry_WithNoRelatedTeam()
    {
        var eventId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        _repo.GetEventByIdAsync(eventId, Arg.Any<CancellationToken>()).Returns(new CalendarEvent
        {
            Id = eventId,
            StartUtc = Instant.FromUtc(2026, 6, 8, 10, 0),
            RecurrenceRule = "FREQ=DAILY",
            RecurrenceTimezone = "UTC",
        });

        await CreateSut().OverrideOccurrenceAsync(
            eventId, Instant.FromUtc(2026, 6, 8, 10, 0),
            new OverrideOccurrenceDto(
                Instant.FromUtc(2026, 6, 8, 14, 0), Instant.FromUtc(2026, 6, 8, 15, 0),
                null, null, null, null));

        await _audit.Received(1).LogAsync(
            CalendarAuditActions.CalendarOccurrenceOverridden, CalendarAuditSubjectTypes.CalendarEvent, eventId,
            Arg.Any<string>(), actor);
    }
}
