using Humans.Base.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Primitives;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Humans.Base;
using Humans.Base.Extensions;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Camps.Contracts;
using Humans.Base.Constants;
using Humans.Events.Contracts;
using Humans.Events.Controllers;
using Humans.Events.Domain;
using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Events.Services.Dtos;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;

namespace Humans.Events.Tests.Controllers;

/// <summary>
/// Authorization coverage for the individual-event edit route
/// (<c>GET/POST /Events/Submit/{eventId}/Edit</c>). The "Edit event" link in
/// moderation lifecycle emails points here. It must serve the submitter and
/// Events admins, return 403 (not 404) for any other signed-in user, and 404
/// only when the event genuinely doesn't exist on this route.
/// </summary>
public class EventsControllerTests
{
    private readonly ILogger<EventsController> _logger = Substitute.For<ILogger<EventsController>>();
    private readonly IEventManagement _guide = Substitute.For<IEventManagement>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly IAuthorizationService _authz = Substitute.For<IAuthorizationService>();
    private readonly IClock _clock = Substitute.For<IClock>();
    private readonly IStringLocalizer<EventsResource> _localizer = Substitute.For<IStringLocalizer<EventsResource>>();

    public EventsControllerTests()
    {
        _guide.SubmitEventAsync(Arg.Any<Event>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult());
        _guide.ResubmitAsync(Arg.Any<Guid>(), Arg.Any<EventEdit>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult());
    }

    [HumansTheory]
    [Xunit.InlineData("SubmissionOpenAt", "0")]
    [Xunit.InlineData("SubmissionCloseAt", "0")]
    [Xunit.InlineData("GuidePublishAt", "0")]
    [Xunit.InlineData("MaxPrintSlots", "0")]
    [Xunit.InlineData("", "0")]
    [Xunit.InlineData("", "10000")]
    public async Task GuideSettings_MissingDatesOrLimit_AreRefused(string omitted, string printLimit)
    {
        var burn = MakeBurnSettings();
        _settings.GetEventSettingsByIdAsync(burn.Id, Arg.Any<CancellationToken>()).Returns(burn);
        _settings.GetActiveEventSettings().Returns(burn);
        _guide.SaveGuideSettingsAsync(null, burn.Id, default, default, default, 0).ReturnsForAnyArgs(true);
        var controller = new EventsAdminController(_guide, _settings,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EventsAdminController>.Instance, _users)
        {
            ControllerContext = BuildController(Guid.NewGuid()).ControllerContext,
        };
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers(options => options.ModelBinderProviders.Insert(0, new LocalDateTimeModelBinderProvider()));
        using var services = registrations.BuildServiceProvider();
        controller.HttpContext.RequestServices = services;
        controller.Url = Substitute.For<IUrlHelper>();
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["EventSettingsId"] = burn.Id.ToString(),
            ["MaxPrintSlots"] = printLimit,
            ["SubmissionOpenAt"] = "2026-07-01T12:00",
            ["SubmissionCloseAt"] = "2026-07-31T12:00",
            ["GuidePublishAt"] = "2026-08-01T12:00",
        };
        if (omitted.Length > 0) fields.Remove(omitted);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(GuideSettingsViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(GuideSettingsViewModel),
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (GuideSettingsViewModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", model);

        var result = await controller.SaveSettings(model);

        if (omitted.Length > 0)
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
            controller.ModelState[omitted]!.Errors.Should().ContainSingle();
            _guide.ReceivedCalls().Should().NotContain(call =>
                call.GetMethodInfo().Name == nameof(IEventManagement.SaveGuideSettingsAsync));
        }
        else
        {
            result.Should().BeOfType<RedirectResult>();
            controller.ModelState.IsValid.Should().BeTrue();
            await _guide.Received(1).SaveGuideSettingsAsync(null, burn.Id,
                new LocalDateTime(2026, 7, 1, 12, 0), new LocalDateTime(2026, 7, 31, 12, 0),
                new LocalDateTime(2026, 8, 1, 12, 0), int.Parse(printLimit, CultureInfo.InvariantCulture));
        }
    }

    [HumansTheory]
    [Xunit.InlineData("IsSensitive")]
    [Xunit.InlineData("IsActive")]
    [Xunit.InlineData("DisplayOrder")]
    public Task CreateCategory_MissingMetadata_SavesNothing(string omitted) =>
        AssertMissingRefusedAsync(typeof(EventCategoryFormViewModel), (c, _, m) => c.CreateCategory((EventCategoryFormViewModel)m), omitted);

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task CreateCategory_ExplicitChoices_AreSaved(bool choice) =>
        AssertChoiceSavedAsync(typeof(EventCategoryFormViewModel), (c, _, m) => c.CreateCategory((EventCategoryFormViewModel)m), choice);

    [HumansTheory]
    [Xunit.InlineData("IsSensitive")]
    [Xunit.InlineData("IsActive")]
    [Xunit.InlineData("DisplayOrder")]
    public Task EditCategory_MissingMetadata_SavesNothing(string omitted) =>
        AssertMissingRefusedAsync(typeof(EventCategoryFormViewModel), (c, id, m) => c.EditCategory(id, (EventCategoryFormViewModel)m), omitted);

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task EditCategory_ExplicitChoices_AreSaved(bool choice) =>
        AssertChoiceSavedAsync(typeof(EventCategoryFormViewModel), (c, id, m) => c.EditCategory(id, (EventCategoryFormViewModel)m), choice);

    [HumansTheory]
    [Xunit.InlineData("IsActive")]
    [Xunit.InlineData("DisplayOrder")]
    public Task CreateVenue_MissingMetadata_SavesNothing(string omitted) =>
        AssertMissingRefusedAsync(typeof(GuideVenueFormViewModel), (c, _, m) => c.CreateVenue((GuideVenueFormViewModel)m), omitted);

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task CreateVenue_ExplicitChoices_AreSaved(bool choice) =>
        AssertChoiceSavedAsync(typeof(GuideVenueFormViewModel), (c, _, m) => c.CreateVenue((GuideVenueFormViewModel)m), choice);

    [HumansTheory]
    [Xunit.InlineData("IsActive")]
    [Xunit.InlineData("DisplayOrder")]
    public Task EditVenue_MissingMetadata_SavesNothing(string omitted) =>
        AssertMissingRefusedAsync(typeof(GuideVenueFormViewModel), (c, id, m) => c.EditVenue(id, (GuideVenueFormViewModel)m), omitted);

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task EditVenue_ExplicitChoices_AreSaved(bool choice) =>
        AssertChoiceSavedAsync(typeof(GuideVenueFormViewModel), (c, id, m) => c.EditVenue(id, (GuideVenueFormViewModel)m), choice);

    private async Task AssertMissingRefusedAsync(
        Type formType, Func<EventsAdminController, Guid, object, Task<IActionResult>> submit, string omitted)
    {
        var (result, controller, model, writes) = await SubmitTaxonomyFormAsync(formType, submit, omitted, false);

        result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
        controller.ModelState[omitted]!.Errors.Should().ContainSingle();
        writes.Should().BeEmpty();
    }

    private async Task AssertChoiceSavedAsync(
        Type formType, Func<EventsAdminController, Guid, object, Task<IActionResult>> submit, bool choice)
    {
        var (result, controller, _, writes) = await SubmitTaxonomyFormAsync(formType, submit, null, choice);

        result.Should().BeOfType<RedirectToActionResult>();
        controller.ModelState.IsValid.Should().BeTrue();
        var saved = writes.Should().ContainSingle().Which.GetArguments()[0];
        if (saved is EventCategory category)
        {
            category.IsSensitive.Should().Be(choice);
            category.IsActive.Should().Be(choice);
            category.DisplayOrder.Should().Be(0);
        }
        else
        {
            var venue = saved.Should().BeOfType<EventVenue>().Which;
            venue.IsActive.Should().Be(choice);
            venue.DisplayOrder.Should().Be(0);
        }
    }

    private async Task<(IActionResult Result, EventsAdminController Controller, object Model,
        IReadOnlyList<NSubstitute.Core.ICall> Writes)> SubmitTaxonomyFormAsync(
        Type type, Func<EventsAdminController, Guid, object, Task<IActionResult>> submit, string? omitted, bool choice)
    {
        var id = Guid.NewGuid();
        _guide.GetCategoryAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EventCategoryView(id, "Old category", "old-category", true, 7, false));
        _guide.GetVenueAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EventVenueView(id, "Old venue", null, null, 7, false));
        var controller = new EventsAdminController(_guide, _settings,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EventsAdminController>.Instance, _users)
        {
            ControllerContext = BuildController(Guid.NewGuid()).ControllerContext,
        };
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        controller.HttpContext.RequestServices = services;
        controller.Url = Substitute.For<IUrlHelper>();
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["Name"] = "Updated",
            ["Slug"] = "updated-category",
            ["DisplayOrder"] = "0",
            ["IsActive"] = choice ? "true" : "false",
            ["IsSensitive"] = choice ? "true" : "false",
        };
        if (omitted is not null) fields.Remove(omitted);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(type);
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = type,
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", model);

        var result = await submit(controller, id, model);
        var writes = _guide.ReceivedCalls().Where(call => call.GetMethodInfo().Name is
            nameof(IEventManagement.CreateCategoryAsync) or nameof(IEventManagement.UpdateCategoryAsync)
            or nameof(IEventManagement.CreateVenueAsync) or nameof(IEventManagement.UpdateVenueAsync)).ToList();
        return (result, controller, model, writes);
    }

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("IsAllDay")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    [Xunit.InlineData("invalidScheduleAllDay")]
    public Task Create_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(false, false, scenario,
            c => c.Author.Create((IndividualEventFormViewModel)c.Model));

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("IsAllDay")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    [Xunit.InlineData("invalidScheduleAllDay")]
    public Task Update_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(false, false, scenario,
            c => c.Author.Update(c.EventId, (IndividualEventFormViewModel)c.Model));

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    public Task BarrioCreate_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(false, true, scenario,
            c => c.Author.BarrioCreate(c.CampSlug, (CampEventFormViewModel)c.Model));

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    public Task BarrioUpdate_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(false, true, scenario,
            c => c.Author.BarrioUpdate(c.CampSlug, c.EventId, (CampEventFormViewModel)c.Model));

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("IsAllDay")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    [Xunit.InlineData("invalidScheduleAllDay")]
    public Task AdminUpdateIndividual_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(true, false, scenario,
            c => ((EventsModerationController)c.Controller).Update(c.EventId, (AdminEventFormViewModel)c.Model));

    [HumansTheory]
    [Xunit.InlineData("StartTime")]
    [Xunit.InlineData("DurationMinutes")]
    [Xunit.InlineData("IsRecurring")]
    [Xunit.InlineData("PriorityRank")]
    [Xunit.InlineData("validBlankRank")]
    [Xunit.InlineData("validFalse")]
    [Xunit.InlineData("validTrue")]
    [Xunit.InlineData("invalidTimeNegative")]
    [Xunit.InlineData("invalidTimeDays")]
    [Xunit.InlineData("invalidTimeOverflow")]
    [Xunit.InlineData("validLastMinute")]
    [Xunit.InlineData("StartDate")]
    [Xunit.InlineData("invalidScheduleEarly")]
    [Xunit.InlineData("invalidScheduleLate")]
    [Xunit.InlineData("validDateEarly")]
    [Xunit.InlineData("validDateLate")]
    public Task AdminUpdateCamp_MissingScheduleFields_ChangesNothing(string scenario) =>
        AssertScheduleFieldsAsync(true, true, scenario,
            c => ((EventsModerationController)c.Controller).Update(c.EventId, (AdminEventFormViewModel)c.Model));

    private sealed record AuthoringCall(
        EventsController Author, Controller Controller, Guid EventId, string CampSlug, object Model);

    private async Task AssertScheduleFieldsAsync(
        bool isModerator, bool isCamp, string scenario, Func<AuthoringCall, Task<IActionResult>> submit)
    {
        var userId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        var valid = scenario.StartsWith("valid", StringComparison.Ordinal);
        var checkedChoices = string.Equals(scenario, "validTrue", StringComparison.Ordinal)
            || string.Equals(scenario, "invalidScheduleAllDay", StringComparison.Ordinal);
        var season = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2026, null, "Camp", "", "en", [],
            default, default, default, default, 1, null, null, null, 0, null, null)
        { LeadUserIds = [userId] };
        var camp = new CampInfo(campId, "camp", "camp@example.org", "", false, 0, [season]);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        StubEditableGuideSettings();
        var timeZoneId = scenario.EndsWith("Early", StringComparison.Ordinal) ? "Europe/Paris" : "Europe/Madrid";
        _settings.GetEventSettingsByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(MakeBurnSettings() with { TimeZoneId = timeZoneId });
        var existing = MakeEvent(isCamp ? campId : null, userId,
            isModerator ? EventStatus.Approved : EventStatus.ResubmitRequested) with
        {
            PriorityRank = isCamp ? 2 : null,
            DurationMinutes = 180,
            IsRecurring = true,
            RecurrenceDays = "0,1",
        };
        _guide.GetEventForModerationAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
        _guide.GetCampEventAsync(existing.Id, campId, Arg.Any<CancellationToken>()).Returns(existing);
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var author = BuildController(userId);
        Controller controller = isModerator
            ? new EventsModerationController(_guide, _settings, _users, _camps,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<EventsModerationController>.Instance)
            { ControllerContext = author.ControllerContext }
            : author;
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers(options => options.ModelBinderProviders.Insert(0, new LocalDateTimeModelBinderProvider()));
        using var services = registrations.BuildServiceProvider();
        controller.HttpContext.RequestServices = services;
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        controller.Url = Substitute.For<IUrlHelper>();
        controller.Url.Action(Arg.Any<Microsoft.AspNetCore.Mvc.Routing.UrlActionContext>()).Returns("/Events");
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["Title"] = "Changed",
            ["Description"] = "Changed description",
            ["CategoryId"] = existing.CategoryId.ToString(),
            ["VenueId"] = Guid.NewGuid().ToString(),
            ["StartDate"] = "2026-08-01",
            ["StartTime"] = "00:00",
            ["DurationMinutes"] = "60",
            ["IsRecurring"] = checkedChoices ? "true" : "false",
            ["RecurrenceDays"] = "0,1",
            ["IsAllDay"] = checkedChoices && !isCamp ? "true" : "false",
            ["PriorityRank"] = "1",
        };
        fields.Remove(isCamp ? "IsAllDay" : "PriorityRank");
        if (string.Equals(scenario, "validBlankRank", StringComparison.Ordinal)) fields["PriorityRank"] = "";
        if (!valid) fields.Remove(scenario);
        if (scenario.StartsWith("invalidTime", StringComparison.Ordinal)
            || string.Equals(scenario, "validLastMinute", StringComparison.Ordinal))
        {
            fields["StartTime"] = scenario switch
            {
                "invalidTimeNegative" => "-01:00:00",
                "invalidTimeDays" => "1.00:00:00",
                "invalidTimeOverflow" => "10675199.02:48:05.4775807",
                _ => "23:59",
            };
        }
        if (scenario.Contains("Schedule", StringComparison.Ordinal) || scenario.StartsWith("validDateE", StringComparison.Ordinal)
            || string.Equals(scenario, "validDateLate", StringComparison.Ordinal))
        {
            fields["StartDate"] = scenario.EndsWith("Early", StringComparison.Ordinal) ? "0001-01-01" : "9999-12-31";
            fields["StartTime"] = scenario switch
            {
                "invalidScheduleEarly" => "00:00",
                "invalidScheduleLate" => "23:30",
                _ => "09:30",
            };
        }
        var type = isModerator ? typeof(AdminEventFormViewModel)
            : isCamp ? typeof(CampEventFormViewModel) : typeof(IndividualEventFormViewModel);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(type);
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = type,
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", model);

        var result = await submit(new AuthoringCall(author, controller, existing.Id, camp.Slug, model));
        var writes = _guide.ReceivedCalls().Where(call => call.GetMethodInfo().Name is
            nameof(IEventManagement.SubmitEventAsync) or nameof(IEventManagement.ResubmitAsync) or nameof(IEventManagement.AdminUpdateAsync)).ToList();
        if (!valid)
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
            if (scenario.StartsWith("invalidTime", StringComparison.Ordinal))
            {
                var errors = controller.ModelState["StartTime"]!.Errors;
                errors.Should().HaveCount(2);
                errors[0].ErrorMessage.Should().Contain(fields["StartTime"].ToString());
                errors[1].ErrorMessage.Should().Contain("StartTime");
            }
            else
            {
                controller.ModelState[scenario.StartsWith("invalidSchedule", StringComparison.Ordinal) ? "StartDate" : scenario]!.Errors.Should().ContainSingle();
            }
            writes.Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            controller.ModelState.IsValid.Should().BeTrue();
            // Create routes persist a new entity; edit routes send an EventEdit by id.
            var args = writes.Should().ContainSingle().Which.GetArguments();
            var saved = args[0] is Event created
                ? new EventEdit(created.CategoryId, created.GuideSharedVenueId, created.Title, created.Description,
                    created.StartAt, created.DurationMinutes, created.LocationNote, created.Host,
                    created.IsRecurring, created.RecurrenceDays, created.PriorityRank)
                : (EventEdit)args[1]!;
            if (args[0] is Guid editedId)
                editedId.Should().Be(existing.Id);
            saved.IsRecurring.Should().Be(checkedChoices);
            if (isCamp)
            {
                int? expectedRank = string.Equals(scenario, "validBlankRank", StringComparison.Ordinal) ? null : 1;
                saved.PriorityRank.Should().Be(expectedRank);
            }
            saved.DurationMinutes.Should().Be(checkedChoices && !isCamp ? 1440 : 60);
            var expectedTime = string.Equals(scenario, "validLastMinute", StringComparison.Ordinal)
                ? new LocalTime(23, 59) : LocalTime.Midnight;
            var expectedDate = new LocalDate(2026, 8, 1);
            if (string.Equals(scenario, "validDateEarly", StringComparison.Ordinal) || string.Equals(scenario, "validDateLate", StringComparison.Ordinal))
            {
                expectedDate = string.Equals(scenario, "validDateEarly", StringComparison.Ordinal)
                    ? new LocalDate(1, 1, 1) : new LocalDate(9999, 12, 31);
                expectedTime = new LocalTime(9, 30);
            }
            saved.StartAt.Should().Be(expectedDate.At(expectedTime)
                .InZoneLeniently(DateTimeZoneProviders.Tzdb[timeZoneId]).ToInstant());
        }

    }

    [HumansFact]
    public Task Create_RecurrenceOutsideEvent_IsRejected() =>
        AssertRecurrenceRejectedAsync(false, c => c.Controller.Create(c.Individual));

    [HumansFact]
    public Task Update_RecurrenceOutsideEvent_IsRejected() =>
        AssertRecurrenceRejectedAsync(false, c => c.Controller.Update(c.EventId, c.Individual));

    [HumansFact]
    public Task BarrioCreate_RecurrenceOutsideEvent_IsRejected() =>
        AssertRecurrenceRejectedAsync(true, c => c.Controller.BarrioCreate(c.CampSlug, c.Barrio));

    [HumansFact]
    public Task BarrioUpdate_RecurrenceOutsideEvent_IsRejected() =>
        AssertRecurrenceRejectedAsync(true, c => c.Controller.BarrioUpdate(c.CampSlug, c.EventId, c.Barrio));

    private sealed record RecurrenceCall(
        EventsController Controller, Guid EventId, string CampSlug,
        IndividualEventFormViewModel Individual, CampEventFormViewModel Barrio);

    private async Task AssertRecurrenceRejectedAsync(bool isCamp, Func<RecurrenceCall, Task<IActionResult>> submit)
    {
        var userId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        var season = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2026, null, "Camp", "", "en", [],
            default, default, default, default, 1, null, null, null, 0, null, null)
        { LeadUserIds = [userId] };
        var camp = new CampInfo(campId, "camp", "camp@example.org", "", false, 0, [season]);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        StubEditableGuideSettings();
        var guideEvent = MakeEvent(isCamp ? campId : null,
            userId, EventStatus.ResubmitRequested);
        _guide.GetEventForModerationAsync(guideEvent.Id, Arg.Any<CancellationToken>()).Returns(guideEvent);
        _guide.GetCampEventAsync(guideEvent.Id, campId, Arg.Any<CancellationToken>()).Returns(guideEvent);
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        controller.Url = Substitute.For<IUrlHelper>();
        controller.Url.Action(Arg.Any<Microsoft.AspNetCore.Mvc.Routing.UrlActionContext>()).Returns("/Events");
        var individual = new IndividualEventFormViewModel
        {
            Title = "Changed",
            StartDate = new LocalDate(2026, 8, 1),
            IsRecurring = true,
            RecurrenceDays = "0,3",
        };
        var barrio = new CampEventFormViewModel
        {
            Title = "Changed",
            StartDate = new LocalDate(2026, 8, 1),
            IsRecurring = true,
            RecurrenceDays = "0,3",
        };

        var result = await submit(new RecurrenceCall(controller, guideEvent.Id, camp.Slug, individual, barrio));

        result.Should().BeOfType<ViewResult>();
        controller.ModelState[nameof(individual.RecurrenceDays)]!.Errors.Should().ContainSingle();
        _guide.ReceivedCalls().Should().NotContain(call =>
            call.GetMethodInfo().Name == nameof(IEventManagement.SubmitEventAsync)
            || call.GetMethodInfo().Name == nameof(IEventManagement.ResubmitAsync));

    }

    [HumansFact]
    public async Task Browse_IndividualEvent_KeepsHostPrivate()
    {
        var userId = Guid.NewGuid();
        var submitterId = Guid.NewGuid();
        StubEditableGuideSettings();
        var approved = new ApprovedEventView(Guid.NewGuid(), null, null, submitterId, Guid.NewGuid(), "music", "Music", false,
            null, "Event", "Description", null, null, Instant.FromUtc(2026, 8, 1, 18, 0), 60, false, null, null);
        _guide.GetApprovedEventsAsync(null, null, null, null, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([approved]);
        var controller = BuildController(userId);

        var result = await controller.Browse(null, null, null, null);

        var browse = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<BrowseViewModel>().Which;
        var item = browse.DayGroups.SelectMany(g => g.Items).Should().ContainSingle().Which;
        item.SubmitterUserId.Should().Be(submitterId);
        item.Host.Should().BeNull();
        await _users.DidNotReceive().GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void SubmissionForms_LocalizeValidationMessages(string culture)
    {
        using var cultureScope = new CultureScope(culture);
        var registrations = new ServiceCollection();
        registrations.AddLogging().AddLocalization();
        registrations.AddControllers().AddDataAnnotationsLocalization(options =>
            options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
        using var services = registrations.BuildServiceProvider();
        var validator = services.GetRequiredService<IObjectModelValidator>();
        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();
        var cases = new (object Model, string Field, string Key, object[] Arguments)[]
        {
            (new IndividualEventFormViewModel(), "Title", "Validation_Required", ["Title"]),
            (new IndividualEventFormViewModel(), "Description", "Validation_Required", ["Description"]),
            (new IndividualEventFormViewModel { Title = new string('x', 81) }, "Title", "Validation_MaxLength", ["Title", 80]),
            (new IndividualEventFormViewModel { Description = new string('x', 451) }, "Description", "Validation_MaxLength", ["Description", 450]),
            (new IndividualEventFormViewModel { LocationNote = new string('x', 121) }, "LocationNote", "Validation_MaxLength", ["Location Note", 120]),
            (new IndividualEventFormViewModel { Host = new string('x', 41) }, "Host", "Validation_MaxLength", ["Host", 40]),
            (new IndividualEventFormViewModel { DurationMinutes = 14 }, "DurationMinutes", "Validation_Range", ["Duration (minutes)", 15, 1440]),
            (new CampEventFormViewModel(), "Title", "Validation_Required", ["Title"]),
            (new CampEventFormViewModel(), "Description", "Validation_Required", ["Description"]),
            (new CampEventFormViewModel(), "PriorityRank", "Validation_Required", ["Priority Rank"]),
            (new CampEventFormViewModel { Title = new string('x', 81) }, "Title", "Validation_MaxLength", ["Title", 80]),
            (new CampEventFormViewModel { Description = new string('x', 451) }, "Description", "Validation_MaxLength", ["Description", 450]),
            (new CampEventFormViewModel { LocationNote = new string('x', 121) }, "LocationNote", "Validation_MaxLength", ["Location Note", 120]),
            (new CampEventFormViewModel { Host = new string('x', 41) }, "Host", "Validation_MaxLength", ["Host", 40]),
            (new CampEventFormViewModel { DurationMinutes = 481 }, "DurationMinutes", "Validation_Range", ["Duration (minutes)", 15, 480]),
            (new CampEventFormViewModel { PriorityRank = 101 }, "PriorityRank", "Validation_Range", ["Priority Rank", 1, 100]),
        };
        foreach (var (model, field, key, arguments) in cases)
        {
            var context = new ActionContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            validator.Validate(context, null, "", model);
            var expected = localizer[key, arguments];
            expected.ResourceNotFound.Should().BeFalse();
            context.ModelState[field]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expected.Value);
        }
    }

    [HumansFact]
    public async Task Edit_NonSubmitterNonAdmin_ReturnsForbid()
    {
        var eventId = StubEvent(submitterId: Guid.NewGuid(), campId: null, EventStatus.ResubmitRequested);
        var controller = BuildController(Guid.NewGuid());

        var result = await controller.Edit(eventId);

        result.Should().BeOfType<ForbidResult>();
    }

    [HumansFact]
    public async Task Edit_AdminNonSubmitter_ReturnsEditForm()
    {
        var eventId = StubEvent(submitterId: Guid.NewGuid(), campId: null, EventStatus.ResubmitRequested);
        StubEditableGuideSettings();
        var firstCategory = new EventCategoryView(Guid.NewGuid(), "First", "first", false, 1, true);
        var secondCategory = firstCategory with { Id = Guid.NewGuid(), DisplayOrder = 2 };
        var firstVenue = new EventVenueView(Guid.NewGuid(), "First", null, null, 1, true);
        var secondVenue = firstVenue with { Id = Guid.NewGuid(), DisplayOrder = 2 };
        _guide.GetActiveCategoriesAsync(Arg.Any<CancellationToken>()).Returns([secondCategory, firstCategory]);
        _guide.GetActiveVenuesAsync(Arg.Any<CancellationToken>()).Returns([secondVenue, firstVenue]);
        var controller = BuildController(Guid.NewGuid(), RoleNames.Admin);

        var result = await controller.Edit(eventId);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        view.ViewName.Should().Be("IndividualEventForm");
        var model = view.Model.Should().BeOfType<IndividualEventFormViewModel>().Subject;
        model.Categories.Select(c => c.Id).Should().Equal(firstCategory.Id, secondCategory.Id);
        model.Venues.Select(v => v.Id).Should().Equal(firstVenue.Id, secondVenue.Id);
    }

    [HumansFact]
    public async Task Edit_Submitter_ReturnsEditForm()
    {
        var submitterId = Guid.NewGuid();
        var eventId = StubEvent(submitterId, campId: null, EventStatus.ResubmitRequested);
        StubEditableGuideSettings();
        var controller = BuildController(submitterId);

        var result = await controller.Edit(eventId);

        result.Should().BeOfType<ViewResult>();
    }

    [HumansFact]
    public async Task Edit_MissingEvent_ReturnsNotFound()
    {
        var eventId = Guid.NewGuid();
        _guide.GetEventForModerationAsync(eventId, Arg.Any<CancellationToken>())
            .Returns((EventInfo?)null);
        var controller = BuildController(Guid.NewGuid(), RoleNames.Admin);

        var result = await controller.Edit(eventId);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Edit_CampEventOnIndividualRoute_ReturnsNotFound()
    {
        var eventId = StubEvent(submitterId: Guid.NewGuid(), campId: Guid.NewGuid(), EventStatus.ResubmitRequested);
        var controller = BuildController(Guid.NewGuid(), RoleNames.Admin);

        var result = await controller.Edit(eventId);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Update_NonSubmitterNonAdmin_ReturnsForbid()
    {
        var eventId = StubEvent(submitterId: Guid.NewGuid(), campId: null, EventStatus.ResubmitRequested);
        var controller = BuildController(Guid.NewGuid());

        var result = await controller.Update(eventId, new IndividualEventFormViewModel());

        result.Should().BeOfType<ForbidResult>();
    }

    [HumansFact]
    public async Task MySubmissions_CampLabel_UsesConfiguredSeason()
    {
        var (controller, _, expected) = await ArrangeCampLabelsAsync(true);

        var list = (await controller.MySubmissions()).Should().BeOfType<ViewResult>().Which;

        list.Model.Should().BeOfType<MySubmissionsViewModel>().Which.Barrios.Single().CampName.Should().Be(expected);
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task BarrioSubmit_CampLabel_UsesConfiguredSeason(bool hasSeason)
    {
        var (controller, _, expected) = await ArrangeCampLabelsAsync(hasSeason);

        var form = (await controller.BarrioSubmit("camp")).Should().BeOfType<ViewResult>().Which;

        form.Model.Should().BeOfType<CampEventFormViewModel>().Which.CampName.Should().Be(expected);
    }

    [HumansFact]
    public async Task BulkUploadTemplate_CampLabel_UsesConfiguredSeason()
    {
        var (controller, campId, expected) = await ArrangeCampLabelsAsync(true);

        (await controller.BulkUploadTemplate("camp")).Should().BeOfType<FileContentResult>();

        await _guide.Received(1).BuildBulkUploadTemplateAsync(campId, expected, Arg.Any<CancellationToken>());
    }

    private async Task<(EventsController Controller, Guid CampId, string Expected)> ArrangeCampLabelsAsync(bool hasSeason)
    {
        var userId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        StubEditableGuideSettings();
        var settings = (await _guide.GetGuideSettingsAsync())! with
        {
            SubmissionOpenAt = Instant.FromUtc(2026, 5, 1, 0, 0),
            SubmissionCloseAt = Instant.FromUtc(2026, 6, 1, 0, 0),
            GuidePublishAt = Instant.FromUtc(2026, 6, 1, 0, 0),
        };
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>()).Returns(settings);
        _clock.GetCurrentInstant().Returns(Instant.FromUtc(2026, 5, 15, 0, 0));
        _settings.GetEventSettingsByIdAsync(settings.EventSettingsId, Arg.Any<CancellationToken>())
            .Returns(MakeBurnSettings() with { Id = settings.EventSettingsId });
        var season = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2026, null, "Guide Camp", "", "en", [],
            default, default, default, default, 1, null, null, null, 0, null, null)
        { LeadUserIds = [userId], EventSettingsId = settings.EventSettingsId };
        var future = season with { Id = Guid.NewGuid(), Year = 2027, Name = "Future Camp", EventSettingsId = Guid.NewGuid() };
        var camp = new CampInfo(campId, "camp", "camp@example.org", "", false, 0,
            hasSeason ? [future, season] : [future]);
        _camps.GetCampsForEventAsync(settings.EventSettingsId, Arg.Any<CancellationToken>())
            .Returns(hasSeason ? [camp with { Seasons = [season] }] : []);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        _guide.GetUserSubmissionsSummaryAsync(userId, Arg.Any<CancellationToken>()).Returns(new EventSubmissionsSummary(0, 0, 0, []));
        _guide.GetCampSubmissionsSummaryAsync(campId, Arg.Any<CancellationToken>())
            .Returns(new EventSubmissionsSummary(0, 0, 0, []));
        _guide.BuildBulkUploadTemplateAsync(campId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        return (controller, campId, hasSeason ? "Guide Camp" : "camp");
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, true)]
    public async Task MySubmissions_UsesOnlyTheGuidesEventForCampManagement(bool workshopLead, bool missingGuide)
    {
        var userId = Guid.NewGuid();
        StubEditableGuideSettings();
        var settings = (await _guide.GetGuideSettingsAsync())! with
        {
            SubmissionOpenAt = Instant.FromUtc(2026, 5, 1, 0, 0),
            SubmissionCloseAt = Instant.FromUtc(2026, 6, 1, 0, 0),
        };
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>()).Returns(missingGuide ? null : settings);
        _settings.GetEventSettingsByIdAsync(settings.EventSettingsId, Arg.Any<CancellationToken>())
            .Returns(MakeBurnSettings() with { Id = settings.EventSettingsId });
        var campId = Guid.NewGuid();
        var selected = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2026, null, "Selected camp", "", "en", [],
            default, default, default, default, 1, null, null, null, 0, null, null)
        {
            EventSettingsId = settings.EventSettingsId,
            LeadUserIds = workshopLead ? [] : [userId],
            WorkshopLeadUserIds = workshopLead ? [userId] : [],
        };
        var selectedCamp = new CampInfo(campId, "selected", "camp@example.org", "", false, 0, [selected]);
        var otherCampId = Guid.NewGuid();
        var unowned = selected with { Id = Guid.NewGuid(), CampId = otherCampId, LeadUserIds = [], WorkshopLeadUserIds = [] };
        var otherEvent = unowned with { Id = Guid.NewGuid(), EventSettingsId = Guid.NewGuid(), LeadUserIds = [userId] };
        var otherCamp = selectedCamp with { Id = otherCampId, Slug = "other", Seasons = [otherEvent, unowned] };
        _camps.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new CampSettingsInfo(2026, [2026]));
        _camps.GetCampsForYearAsync(2026, Arg.Any<CancellationToken>()).Returns([selectedCamp, otherCamp]);
        _camps.GetCampsForEventAsync(settings.EventSettingsId, Arg.Any<CancellationToken>())
            .Returns([selectedCamp, otherCamp with { Seasons = [unowned] }]);
        _guide.GetUserSubmissionsSummaryAsync(userId, Arg.Any<CancellationToken>()).Returns(new EventSubmissionsSummary(0, 0, 0, []));
        _guide.GetCampSubmissionsSummaryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSubmissionsSummary(0, 0, 0, []));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());

        var result = await controller.MySubmissions();

        var model = result.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<MySubmissionsViewModel>().Subject;
        if (missingGuide)
        {
            model.Barrios.Should().BeEmpty();
            _camps.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            model.Barrios.Should().ContainSingle().Which.CampSlug.Should().Be(selectedCamp.Slug);
            model.Barrios[0].CampName.Should().Be("Selected camp");
            await _camps.Received(1).GetCampsForEventAsync(settings.EventSettingsId, Arg.Any<CancellationToken>());
            await _guide.DidNotReceive().GetCampSubmissionsSummaryAsync(otherCampId, Arg.Any<CancellationToken>());
        }
    }

    [HumansFact]
    public async Task MySubmissions_OrdersCampEventsMostRecentlySubmittedFirst()
    {
        var userId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        StubEditableGuideSettings();
        var settings = (await _guide.GetGuideSettingsAsync())!;
        var season = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2026, null, "Camp", "", "en", [],
            default, default, default, default, 1, null, null, null, 0, null, null)
        {
            LeadUserIds = [userId],
            EventSettingsId = settings.EventSettingsId,
        };
        var camp = new CampInfo(campId, "camp", "camp@example.org", "", false, 0, [season]);
        _camps.GetCampsForEventAsync(settings.EventSettingsId, Arg.Any<CancellationToken>()).Returns([camp]);
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>()).Returns(settings with
        {
            SubmissionOpenAt = Instant.FromUtc(2026, 5, 1, 0, 0),
            SubmissionCloseAt = Instant.FromUtc(2026, 6, 1, 0, 0),
        });
        _guide.GetUserSubmissionsSummaryAsync(userId, Arg.Any<CancellationToken>()).Returns(new EventSubmissionsSummary(0, 0, 0, []));
        var older = new EventInfo(
            Guid.NewGuid(), campId, null, userId, Guid.NewGuid(), "Music", "music", false,
            null, "Older", "", null, null, Instant.FromUtc(2026, 8, 1, 18, 0), 60, false,
            null, null, EventStatus.Pending, Instant.FromUtc(2026, 5, 1, 12, 0),
            []);
        var newer = older with { Id = Guid.NewGuid(), Title = "Newer", SubmittedAt = older.SubmittedAt + Duration.FromDays(1) };
        _guide.GetUserSubmissionsSummaryAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new EventSubmissionsSummary(7, 3, 2, [older with { CampId = null }, newer with { CampId = null }]));
        _guide.GetCampSubmissionsSummaryAsync(campId, Arg.Any<CancellationToken>())
            .Returns(new EventSubmissionsSummary(2, 0, 2, [older, newer]));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());

        var result = await controller.MySubmissions();

        var model = result.Should().BeOfType<ViewResult>().Subject.Model
            .Should().BeOfType<MySubmissionsViewModel>().Subject;
        model.Barrios.Should().ContainSingle().Which.Events.Select(e => e.Title)
            .Should().Equal("Newer", "Older");
        model.Personal.SubmittedCount.Should().Be(7);
        model.Personal.ApprovedCount.Should().Be(3);
        model.Personal.PendingCount.Should().Be(2);
        model.Personal.Events.Select(e => e.Title).Should().Equal("Newer", "Older");
    }

    private Guid StubEvent(Guid submitterId, Guid? campId, EventStatus status)
    {
        var guideEvent = MakeEvent(campId, submitterId, status);
        _guide.GetEventForModerationAsync(guideEvent.Id, Arg.Any<CancellationToken>())
            .Returns(guideEvent);
        return guideEvent.Id;
    }

    private const string BulkHeader = "Id,Barrio,Status,Title,Description,Category,Date,StartTime,DurationMinutes,LocationNote,Host,IsRecurring,RecurrenceDays,PriorityRank";

    [HumansTheory]
    [Xunit.InlineData("MissingRequiredColumns\nrow", "Events_Upload_ParseErrorDetail")]
    [Xunit.InlineData(BulkHeader + "\n,Camp,,Bad\"quote,Description,Workshop,2026-08-01,09:30,60,,,false,,1\n", "Events_Upload_ParseFailed")]
    public Task BulkUpload_MalformedCsv_ShowsParseError(string csv, string expectedMessage)
    {
        var file = Substitute.For<IFormFile>();
        file.Length.Returns(100);
        file.OpenReadStream().Returns(_ => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)));
        return AssertBulkRefusedAsync(file, expectedMessage, LogLevel.Warning, null);
    }

    public static IEnumerable<object[]> UnreadableUploads()
    {
        yield return [new IOException("Upload stream unavailable")];
        yield return [new FormatException("Secret upload diagnostics")];
        yield return [new OperationCanceledException("Upload storage cancelled")];
    }

    [HumansTheory]
    [Xunit.MemberData(nameof(UnreadableUploads))]
    public Task BulkUpload_StreamFails_ShowsGenericError(Exception failure)
    {
        var file = Substitute.For<IFormFile>();
        file.Length.Returns(100);
        file.OpenReadStream().Returns(_ => throw failure);
        return AssertBulkRefusedAsync(file, "Events_Upload_ParseFailed", LogLevel.Error, failure);
    }

    private async Task AssertBulkRefusedAsync(IFormFile file, string expectedMessage, LogLevel level, Exception? failure)
    {
        var userId = Guid.NewGuid();
        var camp = new CampInfo(Guid.NewGuid(), "camp", "camp@example.org", "", false, 0, []);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), camp, Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        StubEditableGuideSettings();
        _localizer[Arg.Any<string>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        _localizer[Arg.Any<string>(), Arg.Any<object[]>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        var controller = BuildController(userId);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        controller.HttpContext.RequestServices = services;
        controller.ControllerContext.ActionDescriptor = new ControllerActionDescriptor { ActionName = nameof(EventsController.BulkUploadImport) };
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        controller.Url = Substitute.For<IUrlHelper>();
        var act = () => controller.BulkUploadImport(camp.Slug, file);
        (await act()).Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be(nameof(EventsController.MySubmissions));
        controller.TempData[TempDataKeys.ErrorMessage].Should().Be(expectedMessage);
        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(level);
        args[3].Should().BeSameAs(failure);
        args[2]!.ToString().Should().Contain(camp.Slug);
        _guide.ReceivedCalls().Should().NotContain(c => string.Equals(c.GetMethodInfo().Name, nameof(IEventManagement.BulkImportAsync), StringComparison.Ordinal));

    }

    [HumansFact]
    public Task Create_WindowClosesAfterPreflight_ShowsLocalizedRefusal() =>
        AssertWindowRefusalAsync((c, _, _) => c.Create(new IndividualEventFormViewModel
        {
            Title = "Music",
            Description = "Description",
            VenueId = Guid.NewGuid(),
            CategoryId = Guid.NewGuid(),
            StartDate = new LocalDate(2026, 8, 1),
            DurationMinutes = 60,
        }));

    [HumansFact]
    public Task BarrioCreate_WindowClosesAfterPreflight_ShowsLocalizedRefusal() =>
        AssertWindowRefusalAsync((c, camp, _) => c.BarrioCreate(camp.Slug, new CampEventFormViewModel
        {
            Title = "Music",
            Description = "Description",
            CategoryId = Guid.NewGuid(),
            StartDate = new LocalDate(2026, 8, 1),
            DurationMinutes = 60,
        }));

    [HumansFact]
    public Task BulkUploadImport_WindowClosesAfterPreflight_ShowsLocalizedRefusal() =>
        AssertWindowRefusalAsync((c, camp, file) => c.BulkUploadImport(camp.Slug, file));

    private async Task AssertWindowRefusalAsync(
        Func<EventsController, CampInfo, IFormFile, Task<IActionResult>> submit)
    {
        var userId = Guid.NewGuid();
        var camp = new CampInfo(Guid.NewGuid(), "camp", "camp@example.org", "", false, 0, []);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), camp, Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        StubEditableGuideSettings();
        _guide.SubmitEventAsync(Arg.Any<Event>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult("Events_SubmissionWindowClosed"));
        _guide.BulkImportAsync(camp.Id, userId, Arg.Any<IReadOnlyList<BulkCsvRow>>(),
                Arg.Any<LocalDate>(), Arg.Any<int>(), Arg.Any<DateTimeZone>(), Arg.Any<CancellationToken>())
            .Returns(new BulkImportResult([], 0, 0, RefusalKey: "Events_SubmissionWindowClosed"));
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        controller.Url = Substitute.For<IUrlHelper>();
        const string csv = "Id,Barrio,Status,Title,Description,Category,Date,StartTime,DurationMinutes,LocationNote,Host,IsRecurring,RecurrenceDays,PriorityRank\n,Camp,,Music,Description,Workshop,2026-08-01,09:30,60,,,false,,1\n";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv));
        var file = new FormFile(stream, 0, stream.Length, "file", "events.csv");

        var result = await submit(controller, camp, file);

        result.Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be("MySubmissions");
        controller.TempData["ErrorMessage"].Should().Be("Events_SubmissionWindowClosed");
        controller.TempData.Should().NotContainKey("SuccessMessage");
        controller.TempData.Should().NotContainKey("BulkErrors_camp");

    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    [Xunit.InlineData(false, false, "Events_VenueUnavailable")]
    [Xunit.InlineData(true, false, "Events_VenueUnavailable")]
    public async Task MemberForm_SelectionRefused_KeepsEnteredContent(
        bool edit, bool barrio, string refusalKey = "Events_CategoryUnavailable")
    {
        var field = string.Equals(refusalKey, "Events_VenueUnavailable", StringComparison.Ordinal) ? "VenueId" : "CategoryId";
        var userId = Guid.NewGuid();
        var camp = new CampInfo(Guid.NewGuid(), "camp", "camp@example.org", "", false, 0, []);
        var existing = MakeEvent(barrio ? camp.Id : null, userId, EventStatus.ResubmitRequested);
        _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
        _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), camp, Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        _guide.GetEventForModerationAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
        _guide.GetCampEventAsync(existing.Id, camp.Id, Arg.Any<CancellationToken>()).Returns(existing);
        StubEditableGuideSettings();
        _guide.SubmitEventAsync(Arg.Any<Event>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult(refusalKey, field));
        _guide.ResubmitAsync(existing.Id, Arg.Any<EventEdit>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult(refusalKey, field));
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        controller.Url = Substitute.For<IUrlHelper>();
        _guide.GetActiveCategoriesAsync(Arg.Any<CancellationToken>()).Returns([]);
        _guide.GetActiveVenuesAsync(Arg.Any<CancellationToken>()).Returns([]);
        object model;
        Func<Task<IActionResult>> invoke;
        if (barrio)
        {
            var input = new CampEventFormViewModel
            {
                Title = "Entered title",
                Description = "Entered description",
                CategoryId = Guid.NewGuid(),
                StartDate = new LocalDate(2026, 8, 1),
                DurationMinutes = 60,
            };
            model = input;
            invoke = () => edit ? controller.BarrioUpdate(camp.Slug, existing.Id, input) : controller.BarrioCreate(camp.Slug, input);
        }
        else
        {
            var input = new IndividualEventFormViewModel
            {
                Title = "Entered title",
                Description = "Entered description",
                CategoryId = Guid.NewGuid(),
                VenueId = Guid.NewGuid(),
                StartDate = new LocalDate(2026, 8, 1),
                DurationMinutes = 60,
            };
            model = input;
            invoke = () => edit ? controller.Update(existing.Id, input) : controller.Create(input);
        }
        var result = await invoke();
        var mutation = _guide.ReceivedCalls().Single(call =>
            string.Equals(call.GetMethodInfo().Name, nameof(IEventManagement.SubmitEventAsync), StringComparison.Ordinal)
            || string.Equals(call.GetMethodInfo().Name, nameof(IEventManagement.ResubmitAsync), StringComparison.Ordinal));
        mutation.GetArguments()[^1].Should().Be(CancellationToken.None);
        var inputModel = (EventProposalFormViewModel)model;
        inputModel.Title.Should().Be("Entered title");
        inputModel.Description.Should().Be("Entered description");
        if (model is CampEventFormViewModel campModel) campModel.CampSlug.Should().Be(camp.Slug);
        var view = result.Should().BeOfType<ViewResult>().Which;
        view.Model.Should().BeSameAs(model);
        view.ViewName.Should().Be(barrio ? "BarrioEventForm" : "IndividualEventForm");
        controller.ModelState[field]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(refusalKey);
        controller.TempData.Should().NotContainKey("SuccessMessage");
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task ExistingEventEdits_Schedule_UsesRecordsTimezone(bool campEvent, bool post)
    {
        var userId = Guid.NewGuid();
        StubEditableGuideSettings();
        var original = MakeBurnSettings() with
        {
            Year = 2025,
            GateOpeningDate = new LocalDate(2025, 8, 1),
            EventEndOffset = 6,
            TimeZoneId = "America/New_York",
        };
        var localStart = original.GateOpeningDate.At(new LocalTime(10, 30));
        var start = localStart.InZoneLeniently(DateTimeZoneProviders.Tzdb[original.TimeZoneId]).ToInstant();
        var campId = campEvent ? Guid.NewGuid() : (Guid?)null;
        var entry = MakeEvent(campId, userId, EventStatus.ResubmitRequested) with
        {
            EventSettingsId = original.Id,
            StartAt = start,
            IsRecurring = true,
            RecurrenceDays = "0,6",
        };
        _settings.GetEventSettingsByIdAsync(original.Id, Arg.Any<CancellationToken>()).Returns(original);
        _guide.GetEventForModerationAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        if (campId is { } id)
        {
            var camp = new CampInfo(id, "camp", "camp@example.org", "", false, 0, []);
            _camps.GetCampBySlugAsync(camp.Slug, Arg.Any<CancellationToken>()).Returns(camp);
            _guide.GetCampEventAsync(entry.Id, id, Arg.Any<CancellationToken>()).Returns(entry);
            _authz.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), camp, Arg.Any<IEnumerable<IAuthorizationRequirement>>())
                .Returns(AuthorizationResult.Success());
        }
        _localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = BuildController(userId);
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        if (!post)
        {
            var result = campEvent
                ? await controller.BarrioEdit("camp", entry.Id)
                : await controller.Edit(entry.Id);
            var model = result.Should().BeOfType<ViewResult>().Subject.Model.Should().BeAssignableTo<EventProposalFormViewModel>().Subject;
            model.StartDate.Should().Be(new LocalDate(2025, 8, 1));
            model.StartTime.Should().Be(new LocalTime(10, 30));
            model.TimeZoneId.Should().Be(original.TimeZoneId);
            model.EventDays.Should().HaveCount(7);
        }
        else
        {
            EventProposalFormViewModel model = campEvent
                ? new CampEventFormViewModel { DurationMinutes = 60 }
                : new IndividualEventFormViewModel { DurationMinutes = 60 };
            model.Title = "Edited";
            model.Description = "Description";
            model.StartDate = new LocalDate(2025, 8, 1);
            model.StartTime = new LocalTime(10, 30);
            model.IsRecurring = true;
            model.RecurrenceDays = "0,6";
            model.CategoryId = entry.CategoryId;
            if (model is IndividualEventFormViewModel individual) individual.VenueId = entry.GuideSharedVenueId!.Value;
            var result = campEvent
                ? await controller.BarrioUpdate("camp", entry.Id, (CampEventFormViewModel)model)
                : await controller.Update(entry.Id, (IndividualEventFormViewModel)model);
            result.Should().BeOfType<RedirectToActionResult>();
            await _guide.Received(1).ResubmitAsync(entry.Id,
                Arg.Is<EventEdit>(edit => edit.StartAt == start && string.Equals(edit.RecurrenceDays, "0,6", StringComparison.Ordinal)), Arg.Any<CancellationToken>());
        }
    }

    private void StubEditableGuideSettings()
    {
        _guide.SubmitEventAsync(Arg.Any<Event>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new EventSaveResult());
        var settingsId = Guid.NewGuid();
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new EventGuideSettingsView(
                Id: Guid.NewGuid(),
                EventSettingsId: settingsId,
                SubmissionOpenAt: Instant.MinValue,
                SubmissionCloseAt: Instant.MaxValue,
                GuidePublishAt: Instant.MaxValue,
                MaxPrintSlots: 100,
                TimeZoneId: "Europe/Madrid"));
        _settings.GetEventSettingsByIdAsync(settingsId, Arg.Any<CancellationToken>())
            .Returns(MakeBurnSettings());
        _guide.GetActiveCategoriesAsync(Arg.Any<CancellationToken>())
            .Returns([]);
        _guide.GetActiveVenuesAsync(Arg.Any<CancellationToken>())
            .Returns([]);
    }

    private EventsController BuildController(Guid currentUserId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, currentUserId.ToString()) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));

        _users.GetUserInfoAsync(currentUserId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(MakeUserInfo(currentUserId, "Current User")));

        return new EventsController(_guide, _settings, _users, _camps, _authz, _clock, _logger, _localizer)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = principal },
            },
        };
    }

    private static EventSettingsInfo MakeBurnSettings() => new(
        Id: Guid.NewGuid(),
        EventName: "Test Burn",
        Year: 2026,
        TimeZoneId: "Europe/Madrid",
        GateOpeningDate: new LocalDate(2026, 8, 1),
        BuildStartOffset: 0,
        EventEndOffset: 2,
        StrikeEndOffset: 0,
        EarlyEntryCapacity: new Dictionary<int, int>(),
        BarriosEarlyEntryAllocation: null,
        EarlyEntryClose: null);

    private static EventInfo MakeEvent(Guid? campId, Guid submitterId, EventStatus status) => new(
        Guid.NewGuid(), campId, campId == null ? Guid.NewGuid() : null, submitterId, Guid.NewGuid(),
        "Music", "music", false, null, "Test Event", "Description", null, null,
        Instant.FromUtc(2026, 8, 1, 18, 0), 60, false, null, null, status,
        Instant.FromUtc(2026, 7, 1, 0, 0), []);

    private static UserInfo MakeUserInfo(Guid userId, string burnerName)
    {
        var profile = UserFixtures.Profile();
        var user = new User
        {
            Id = userId,
            BurnerName = burnerName,
            FirstName = "Test",
            LastName = "User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        };
        return UserInfo.Create(
            user: user,
            userEmails: [],
            externalLogins: [],
            profile: profile);
    }
}
