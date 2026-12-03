using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using System.Text.RegularExpressions;
using System.Security.Claims;
using System.Globalization;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Settings.Contracts;
using Humans.Settings.Controllers;
using Humans.Settings.Models;
using Humans.Settings.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NodaTime;
using NSubstitute;
using TestContext = Xunit.TestContext;

namespace Humans.Settings.Tests;

/// <summary>Rejected event saves preserve the submitted form and field errors.</summary>
public sealed class SettingsAdminControllerTests
{
    public enum SettingsMutation { SaveForm, SetTimeZone, Activate }

    private readonly ISettingsWriteService _settings = Substitute.For<ISettingsWriteService>();
    private readonly IUserService _users = Substitute.For<IUserService>();

    public SettingsAdminControllerTests()
    {
        _settings.SaveEventSettingsAsync(Arg.Any<EventSettingsInfo>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(true));
    }

    private SettingsAdminController BuildSut()
    {
        var controller = new SettingsAdminController(_settings, _users);
        var actorId = Guid.NewGuid();
        _users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actorId }, [], [], null));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }

    [HumansTheory]
    [Xunit.InlineData(SettingsMutation.SaveForm, AccountScenario.Merged)]
    [Xunit.InlineData(SettingsMutation.SaveForm, AccountScenario.Missing)]
    [Xunit.InlineData(SettingsMutation.SetTimeZone, AccountScenario.Merged)]
    [Xunit.InlineData(SettingsMutation.SetTimeZone, AccountScenario.Missing)]
    [Xunit.InlineData(SettingsMutation.Activate, AccountScenario.Merged)]
    [Xunit.InlineData(SettingsMutation.Activate, AccountScenario.Missing)]
    public async Task Mutations_Account_ResolvedBeforeWrite(SettingsMutation action, AccountScenario account)
    {
        var controller = BuildSut();
        var cookieId = Guid.Parse(controller.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var survivorId = Guid.NewGuid();
        var ct = Xunit.TestContext.Current.CancellationToken;
        controller.HttpContext.RequestAborted = ct;
        _users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(ct);
            return new ValueTask<UserInfo?>(account == AccountScenario.Missing ? null :
                UserInfo.Create(new User { Id = survivorId }, [], [], null));
        });
        _settings.SaveTimeZoneAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(true));
        _settings.ActivateEventSettingsAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(true));
        var eventId = Guid.NewGuid();
        Func<Task<IActionResult>> invoke = action switch
        {
            SettingsMutation.SaveForm => () => controller.Index(MakeForm(eventId, false), ct),
            SettingsMutation.SetTimeZone => () => controller.TimeZone("Europe/Madrid", ct),
            SettingsMutation.Activate => () => controller.Activate(eventId, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

        if (account == AccountScenario.Missing)
            (await invoke()).Should().BeOfType<ChallengeResult>();
        else
        {
            (await invoke()).Should().BeOfType<RedirectResult>();
            var write = _settings.ReceivedCalls().Should().ContainSingle().Subject;
            write.GetArguments()[1].Should().Be(survivorId);
            write.GetArguments()[2].Should().Be(ct);
            return;
        }

        _settings.ReceivedCalls().Should().BeEmpty();
        controller.TempData.Should().BeEmpty();
    }

    private static EventSettingsViewModel MakeForm(Guid? id, bool isActive) => new()
    {
        Id = id,
        EventName = "Nowhere 2026",
        GateOpeningDate = "2026-07-09",
        IsActive = isActive,
    };

    [HumansTheory]
    [Xunit.InlineData("Id", false)]
    [Xunit.InlineData("BuildStartOffset", false)]
    [Xunit.InlineData("EventEndOffset", false)]
    [Xunit.InlineData("StrikeEndOffset", false)]
    [Xunit.InlineData("EarlyEntryCapacityJson", false)]
    [Xunit.InlineData("BarriosEarlyEntryAllocationJson", false)]
    [Xunit.InlineData("EarlyEntryClose", false)]
    [Xunit.InlineData("EarlyEntryStartOffset", false)]
    [Xunit.InlineData("IsActive", false)]
    [Xunit.InlineData("IsOffSeason", false)]
    [Xunit.InlineData("", false)]
    [Xunit.InlineData("", true)]
    public async Task EventForm_MissingValues_IsRefused(string omitted, bool blankOptional)
    {
        var id = Guid.NewGuid();
        var controller = BuildSut();
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        controller.HttpContext.RequestServices = services;
        var fields = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase)
        {
            ["Id"] = blankOptional ? "" : id.ToString(),
            ["EventName"] = "Nowhere 2026",
            ["GateOpeningDate"] = "2026-07-09",
            ["BuildStartOffset"] = "-30",
            ["EventEndOffset"] = blankOptional ? "0" : "7",
            ["StrikeEndOffset"] = blankOptional ? "0" : "10",
            ["EarlyEntryCapacityJson"] = blankOptional ? "{}" : "{\"-7\":50}",
            ["BarriosEarlyEntryAllocationJson"] = blankOptional ? "" : "{\"-7\":40}",
            ["EarlyEntryClose"] = blankOptional ? "" : "2026-07-01T12:00:00Z",
            ["EarlyEntryStartOffset"] = blankOptional ? "" : "-7",
            ["IsActive"] = blankOptional ? "false" : "true",
            ["IsOffSeason"] = blankOptional ? "false" : "true"
        };
        if (omitted.Length > 0) fields.Remove(omitted);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(EventSettingsViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(EventSettingsViewModel)
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (EventSettingsViewModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, binding.ValidationState, "", model);

        var result = await controller.Index(model, TestContext.Current.CancellationToken);

        if (omitted.Length > 0)
        {
            _settings.ReceivedCalls().Should().BeEmpty();
            controller.ModelState[omitted]!.Errors.Should().ContainSingle();
            result.Should().BeOfType<ViewResult>();
            controller.TempData.Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectResult>();
            controller.ModelState.IsValid.Should().BeTrue();
            var saved = Xunit.Assert.IsType<EventSettingsInfo>(_settings.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0]);
            saved.Id.Should().NotBe(Guid.Empty);
            if (!blankOptional) saved.Id.Should().Be(id);
            saved.BuildStartOffset.Should().Be(-30);
            saved.EventEndOffset.Should().Be(blankOptional ? 0 : 7);
            saved.StrikeEndOffset.Should().Be(blankOptional ? 0 : 10);
            saved.EarlyEntryCapacity.Should().BeEquivalentTo(blankOptional ? new Dictionary<int, int>() : new() { [-7] = 50 });
            saved.BarriosEarlyEntryAllocation.Should().BeEquivalentTo(blankOptional ? null : new Dictionary<int, int> { [-7] = 40 });
            saved.EarlyEntryClose.Should().Be(blankOptional ? null : Instant.FromUtc(2026, 7, 1, 12, 0));
            saved.EarlyEntryStartOffset.Should().Be(blankOptional ? null : -7);
            saved.Status.Should().Be(blankOptional ? EventSettingsStatus.Inactive : EventSettingsStatus.Active);
            saved.IsOffSeason.Should().Be(!blankOptional);
        }
    }

    [HumansFact]
    public async Task Index_Post_RedirectsBackToTheRowItJustSaved()
    {
        // Deactivating takes the row off the tab's default; without the id it would be
        // stranded and the next save would mint another one.
        var id = Guid.NewGuid();

        var result = await BuildSut().Index(MakeForm(id, isActive: false), TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be($"/Settings?event={id}#event");
        await _settings.Received(1).SaveEventSettingsAsync(
            Arg.Is<EventSettingsInfo>(s => s.Id == id && s.Status == EventSettingsStatus.Inactive),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task IndexPost_NoId_MintsNewCycle()
    {
        var sut = BuildSut();

        var result = await sut.Index(MakeForm(id: null, isActive: false), TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>();
        await _settings.Received(1).SaveEventSettingsAsync(
            Arg.Is<EventSettingsInfo>(s => s.Id != Guid.Empty), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task IndexPost_ActivationConflict_RendersSubmission()
    {
        const string conflict =
            "Only one event settings row can be Active at a time — deactivate the current one first.";
        _settings.SaveEventSettingsAsync(Arg.Any<EventSettingsInfo>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(false, conflict));
        var sut = BuildSut();
        var id = Guid.NewGuid();

        var result = await sut.Index(MakeForm(id, isActive: true), TestContext.Current.CancellationToken);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        ((EventSettingsViewModel)view.ViewData[nameof(EventSettingsViewModel)]!).Id.Should().Be(id);
        sut.ModelState[string.Empty]!.Errors.Single().ErrorMessage.Should().Be(conflict);
        sut.TempData.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Index_Post_DependencyFailurePropagatesWithoutAnOperatorConflictFlash()
    {
        var failure = new InvalidOperationException("Storage operation failed");
        _settings.SaveEventSettingsAsync(Arg.Any<EventSettingsInfo>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<EventSettingsSaveResult>(failure));
        var sut = BuildSut();

        Func<Task> act = async () => await sut.Index(MakeForm(Guid.NewGuid(), isActive: true), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        sut.TempData.Should().BeEmpty();
    }

    [HumansFact]
    public async Task IndexPost_InvalidModel_RendersSubmission()
    {
        var sut = BuildSut();
        sut.ModelState.AddModelError(nameof(EventSettingsViewModel.EventName), "Event name is required.");

        var model = MakeForm(Guid.NewGuid(), isActive: false);
        model.EventName = string.Empty;
        sut.ModelState.SetModelValue(nameof(model.BuildStartOffset), string.Empty, string.Empty);
        sut.ModelState.AddModelError(nameof(model.BuildStartOffset), "Build start is required.");

        var result = await sut.Index(model, TestContext.Current.CancellationToken);

        result.Should().BeOfType<ViewResult>().Which.ViewName.Should().Be("~/Views/Settings/Index.cshtml");
        sut.ViewData[nameof(EventSettingsViewModel)].Should().BeSameAs(model);
        var html = await RenderFormAsync(model, sut.ModelState);
        Regex.Match(html, "<input[^>]*id=\"BuildStartOffset\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(1)).Value.Should().Contain("value=\"\"");
        html.Should().Contain("data-valmsg-for=\"BuildStartOffset\"").And.Contain("Build start is required.");
        html.Should().Contain("data-valmsg-for=\"EventName\"").And.Contain("Event name is required.");
        sut.ModelState[nameof(EventSettingsViewModel.EventName)]!.Errors.Single().ErrorMessage
            .Should().Be("Event name is required.");
        sut.TempData.Should().BeEmpty();
        await _settings.DidNotReceiveWithAnyArgs().SaveEventSettingsAsync(default!, default);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task IndexPost_ParseErrors_RendersSubmission(bool existing)
    {
        var sut = BuildSut();
        var model = MakeForm(existing ? Guid.NewGuid() : null, isActive: false);
        model.EventName = "Edited event";
        model.GateOpeningDate = "not a date";
        model.BuildStartOffset = -40;
        model.EarlyEntryCapacityJson = "{unfinished";
        model.BarriosEarlyEntryAllocationJson = "{also unfinished";
        model.EarlyEntryClose = "not an instant";

        var result = await sut.Index(model, TestContext.Current.CancellationToken);

        var view = result.Should().BeOfType<ViewResult>().Subject;
        view.ViewName.Should().Be("~/Views/Settings/Index.cshtml");
        view.ViewData[nameof(EventSettingsViewModel)].Should().BeSameAs(model);
        sut.ModelState.Keys.Should().BeEquivalentTo([
            nameof(model.GateOpeningDate), nameof(model.EarlyEntryClose),
            nameof(model.EarlyEntryCapacityJson), nameof(model.BarriosEarlyEntryAllocationJson)]);
        sut.ModelState.Values.Should().AllSatisfy(state => state.Errors.Should().ContainSingle());
        sut.TempData.Should().BeEmpty();
        await _settings.DidNotReceiveWithAnyArgs().SaveEventSettingsAsync(default!, default);
    }

    [HumansFact]
    public async Task IndexPost_NoActor_Challenges()
    {
        // Every save is audited by actor, so a principal carrying no usable id is
        // challenged rather than saved anonymously.
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };
        var sut = new SettingsAdminController(_settings, _users)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };

        var result = await sut.Index(
            MakeForm(Guid.NewGuid(), isActive: false), TestContext.Current.CancellationToken);

        result.Should().BeOfType<ChallengeResult>();
        await _settings.DidNotReceiveWithAnyArgs().SaveEventSettingsAsync(default!, default);
    }

    [HumansFact]
    public async Task Activate_Post_RedirectsToTheEventItMadeActive()
    {
        var id = Guid.NewGuid();
        _settings.ActivateEventSettingsAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(true));

        var result = await BuildSut().Activate(id, TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be($"/Settings?event={id}#event");
    }

    [HumansFact]
    public async Task Activate_Refused_FlashesReason()
    {
        var id = Guid.NewGuid();
        _settings.ActivateEventSettingsAsync(id, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(false, "That event no longer exists."));
        var sut = BuildSut();

        var result = await sut.Activate(id, TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#event");
        sut.TempData[TempDataKeys.ErrorMessage].Should().Be("That event no longer exists.");
    }

    [HumansFact]
    public async Task TimeZonePost_Saved_RedirectsToTab()
    {
        _settings.SaveTimeZoneAsync("Atlantic/Canary", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(true));
        var sut = BuildSut();

        var result = await sut.TimeZone("Atlantic/Canary", TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#event");
        sut.TempData.Should().ContainKey(TempDataKeys.SuccessMessage);
    }

    [HumansFact]
    public async Task TimeZonePost_Refused_FlashesReason()
    {
        _settings.SaveTimeZoneAsync("Mars/Olympus", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new EventSettingsSaveResult(false, "Invalid IANA timezone ID."));
        var sut = BuildSut();

        var result = await sut.TimeZone("Mars/Olympus", TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#event");
        sut.TempData[TempDataKeys.ErrorMessage].Should().Be("Invalid IANA timezone ID.");
    }
    private static async Task<string> RenderFormAsync(EventSettingsViewModel model, ModelStateDictionary state)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SettingsAdminControllerTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(SettingsAdminController).Assembly);
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns("/Settings/Admin");
        var urls = Substitute.For<IUrlHelperFactory>();
        urls.GetUrlHelper(Arg.Any<ActionContext>()).Returns(url);
        builder.Services.AddSingleton(urls);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var view = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, "/Views/Shared/_EventSettingsForm.cshtml", isMainPage: false);
        view.Success.Should().BeTrue();
        var http = new DefaultHttpContext { RequestServices = services };
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
        var route = new RouteData();
        route.Values["controller"] = "SettingsAdmin";
        route.Values["action"] = "Index";
        var action = new ActionContext(http, route, new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), state) { Model = model };
        using var writer = new StringWriter();
        var context = new ViewContext(action, view.View!, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());
        await view.View!.RenderAsync(context);
        return writer.ToString();
    }

}
