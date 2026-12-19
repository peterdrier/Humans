using AwesomeAssertions;
using Humans.Base;
using Humans.Base.Extensions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Primitives;
using Humans.Base.Constants;
using Humans.Issues.Controllers;
using Humans.Issues.Contracts;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Humans.Issues.Domain;
using Humans.Issues.Models;
using Humans.Issues.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Humans.Issues.Tests.Controllers;

public sealed class IssuesControllerTests
{
    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detail_CarriesIdentityIds_WithoutLoadingDisplayUsers(bool partial)
    {
        using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        var reporterId = Guid.NewGuid();
        var resolverId = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.GetIssueByIdAsync(issueId, Arg.Any<CancellationToken>()).Returns(
            new IssueDetail(issueId, IssueStatus.Resolved, default, null, "Title", "Details",
                null, null, null, null, reporterId, Guid.NewGuid(), resolverId, null, null,
                default, default, default(NodaTime.Instant), 1));
        issues.GetThreadAsync(issueId, Arg.Any<CancellationToken>()).Returns(
            [
                new IssueCommentEvent(Guid.NewGuid(), default, reporterId, "Reporter", true, "Comment"),
                new IssueAuditEvent(default, resolverId, "Resolver", "Resolved", "Closed"),
                new IssueAuditEvent(default, null, null, "System", "Automatic"),
            ]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(reporterId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = reporterId }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(),
                Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Failed());
        var controller = new IssuesController(issues, authorization, users, new IssueSectionRouting([]),
            services.GetRequiredService<IStringLocalizer<IssuesResource>>(), NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, reporterId.ToString())], "test")),
                },
            },
        };

        var result = await controller.Detail(issueId, partial);

        if (partial)
        {
            var model = result.Should().BeOfType<PartialViewResult>().Which.Model
                .Should().BeOfType<IssueDetailViewModel>().Which;
            model.ReporterUserId.Should().Be(reporterId);
            model.ResolvedByUserId.Should().Be(resolverId);
            model.Thread.Select(e => e.ActorUserId).Should().Equal(reporterId, resolverId, null);
        }
        else
            result.Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be("Index");
        await users.DidNotReceive().GetUserInfosAsync(
            Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task SectionRefusals_EachKind_AreLocalized(string culture)
    {
        using var scope = new CultureScope(culture);
        using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        var localizer = services.GetRequiredService<IStringLocalizer<IssuesResource>>();
        var actor = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.GetIssueByIdAsync(issueId, Arg.Any<CancellationToken>()).Returns(
            new IssueDetail(issueId, IssueStatus.Resolved, default, "Camps", "Existing", "Details",
                null, null, null, null, actor, Guid.NewGuid(), actor, 42, null, default, default, null, 0));
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test")),
        };
        var controller = new IssuesController(issues, authorization, users, new IssueSectionRouting([]),
            localizer, NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };
        foreach (var mutation in new[]
        {
            IssueMutationResult.Refused("English API reason", "Issue_Section_TooLong", 64),
            IssueMutationResult.Refused("English API reason", "Issue_Section_Terminal"),
            IssueMutationResult.Failed("English API failure"),
        })
        {
            issues.UpdateSectionAsync(issueId, "Teams").Returns(mutation);

            (await controller.UpdateSection(issueId, new UpdateIssueSectionModel { Section = "Teams" }))
                .Should().BeOfType<RedirectToActionResult>();

            var expected = mutation.ErrorKey is { } key
                ? mutation.ErrorLimit is { } limit ? localizer[key, limit].Value : localizer[key].Value
                : localizer["Issue_Error"].Value;
            controller.TempData["ErrorMessage"].Should().Be(expected);
            expected.Should().NotContain("English API");
            if (mutation.ErrorLimit is not null) expected.Should().Contain("64");
        }
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void SubmissionForm_InvalidInput_LocalizesErrors(string culture)
    {
        using var cultureScope = new CultureScope(culture);
        var registrations = new ServiceCollection().AddLogging().AddLocalization();
        registrations.AddControllers().AddDataAnnotationsLocalization(options =>
            options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
        using var services = registrations.BuildServiceProvider();
        var validator = services.GetRequiredService<IObjectModelValidator>();
        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();

        void AssertErrors(SubmitIssueViewModel model, params (string Field, string Key, object[] Arguments)[] errors)
        {
            var context = new ActionContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            validator.Validate(context, null, "", model);
            foreach (var (field, key, arguments) in errors)
            {
                var expected = localizer[key, arguments];
                expected.ResourceNotFound.Should().BeFalse();
                context.ModelState[field]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expected.Value);
            }
        }

        AssertErrors(new SubmitIssueViewModel(),
            ("Title", "Validation_Required", []), ("Description", "Validation_Required", []));
        AssertErrors(new SubmitIssueViewModel
        {
            Title = new string('x', 201),
            Description = new string('x', 5001),
            Section = new string('x', 65),
            PageUrl = new string('x', 2001),
            UserAgent = new string('x', 1001),
            AdditionalContext = new string('x', 2001),
        },
            ("Title", "Validation_MaxLength", ["", 200]),
            ("Description", "Validation_MaxLength", ["", 5000]),
            ("Section", "Validation_MaxLength", ["", 64]),
            ("PageUrl", "Validation_MaxLength", ["", 2000]),
            ("UserAgent", "Validation_MaxLength", ["", 1000]),
            ("AdditionalContext", "Validation_MaxLength", ["", 2000]));
    }

    private static (IssuesController Controller, IIssuesService Issues, Guid IssueId) ArrangeInvalidTriage(string field, bool allowed)
    {
        var viewerId = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.GetIssueByIdAsync(issueId, Arg.Any<CancellationToken>()).Returns(
            new IssueDetail(issueId, IssueStatus.Resolved, default, "Camps", "Existing", "Details",
                null, null, null, null, viewerId, Guid.NewGuid(), viewerId, 42, null, default, default, null, 0));
        issues.UpdateStatusAsync(issueId, Arg.Any<IssueStatus>())
            .Returns(IssueMutationResult.Success());
        issues.UpdateAssigneeAsync(issueId, Arg.Any<Guid?>())
            .Returns(IssueMutationResult.Success());
        issues.UpdateSectionAsync(issueId, Arg.Any<string?>())
            .Returns(IssueMutationResult.Success());
        issues.SetGitHubIssueNumberAsync(issueId, Arg.Any<int?>())
            .Returns(IssueMutationResult.Success());
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(viewerId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = viewerId }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        var localizer = Substitute.For<IStringLocalizer<IssuesResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, viewerId.ToString())], "test")),
        };
        var controller = new IssuesController(issues, authorization, users, new IssueSectionRouting([]),
            localizer, NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };
        controller.ModelState.AddModelError(field, "Malformed input.");
        return (controller, issues, issueId);
    }

    private static void AssertNothingMutated(IActionResult result, IIssuesService issues, bool allowed)
    {
        if (allowed) result.Should().BeOfType<BadRequestObjectResult>();
        else result.Should().BeOfType<ForbidResult>();
        issues.ReceivedCalls().Where(call => call.GetMethodInfo().Name is "UpdateStatusAsync" or "UpdateAssigneeAsync" or "UpdateSectionAsync" or "SetGitHubIssueNumberAsync")
            .Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateStatus_InvalidBinding_ChangesNothing(bool allowed)
    {
        var (controller, issues, issueId) = ArrangeInvalidTriage("status", allowed);
        AssertNothingMutated(await controller.UpdateStatus(issueId, new UpdateIssueStatusModel()), issues, allowed);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAssignee_InvalidBinding_ChangesNothing(bool allowed)
    {
        var (controller, issues, issueId) = ArrangeInvalidTriage("assignee", allowed);
        AssertNothingMutated(await controller.UpdateAssignee(issueId, new UpdateIssueAssigneeModel()), issues, allowed);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateSection_InvalidBinding_ChangesNothing(bool allowed)
    {
        var (controller, issues, issueId) = ArrangeInvalidTriage("section", allowed);
        AssertNothingMutated(
            await controller.UpdateSection(issueId, new UpdateIssueSectionModel { Section = new string('x', 65) }), issues, allowed);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetGitHubIssue_InvalidBinding_ChangesNothing(bool allowed)
    {
        var (controller, issues, issueId) = ArrangeInvalidTriage("github", allowed);
        AssertNothingMutated(await controller.SetGitHubIssue(issueId, new SetIssueGitHubIssueModel()), issues, allowed);
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("0")]
    public async Task Triage_NoPostedStatus_ChangesNothing(string? postedStatus)
    {
        var actor = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.GetIssueByIdAsync(issueId, Arg.Any<CancellationToken>()).Returns(
            new IssueDetail(issueId, IssueStatus.Resolved, default, "Camps", "Existing", "Details",
                null, null, null, null, actor, Guid.NewGuid(), actor, 42, null, default, default, null, 0));
        issues.UpdateStatusAsync(issueId, Arg.Any<IssueStatus>())
            .Returns(IssueMutationResult.Success());
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test")),
        };
        var localizer = Substitute.For<IStringLocalizer<IssuesResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = new IssuesController(issues, authorization, users, new IssueSectionRouting([]),
            localizer, NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>(),
        };
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal);
        if (postedStatus is not null) fields["Status"] = postedStatus;
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(UpdateIssueStatusModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(UpdateIssueStatusModel),
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (UpdateIssueStatusModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", model);

        var result = await controller.UpdateStatus(issueId, model);

        if (postedStatus is null)
        {
            result.Should().BeOfType<BadRequestObjectResult>();
            controller.ModelState["Status"]!.Errors.Should().ContainSingle();
            issues.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == nameof(IIssuesService.UpdateStatusAsync));
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            await issues.Received(1).UpdateStatusAsync(issueId, IssueStatus.Triage);
        }
    }

    [HumansTheory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "0")]
    [InlineData(true, "0")]
    [InlineData(false, "Feature")]
    [InlineData(true, "Feature")]
    public async Task Submission_NoCategory_CreatesNothing(bool ajax, string? category)
    {
        var actor = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.SubmitIssueAsync(default, default!, default!, default, default, default, default, default)
            .ReturnsForAnyArgs(new IssueSubmissionResult(new Issue { Id = issueId }));
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test")),
        };
        if (ajax) http.Request.Headers.XRequestedWith = "XMLHttpRequest";
        var localizer = Substitute.For<IStringLocalizer<IssuesResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = new IssuesController(issues, Substitute.For<IAuthorizationService>(), users, new IssueSectionRouting([]),
            localizer, NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>(),
        };
        var fields = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase)
        {
            ["Title"] = "Title",
            ["Description"] = "Description",
        };
        if (category is not null) fields["Category"] = category;
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(SubmitIssueViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(SubmitIssueViewModel),
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (SubmitIssueViewModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, binding.ValidationState, "", model);

        var result = await controller.Submit(model);

        if (category is null)
        {
            if (ajax) result.Should().BeOfType<BadRequestObjectResult>();
            else result.Should().BeOfType<ViewResult>().Which.ViewName.Should().Be("New");
            controller.ModelState["Category"]!.Errors.Should().ContainSingle();
        }
        else
        {
            if (ajax) result.Should().BeOfType<JsonResult>();
            else result.Should().BeOfType<RedirectToActionResult>();
            await issues.Received(1).SubmitIssueAsync(Enum.Parse<IssueCategory>(category), "Title", "Description",
                null, null, null, null, null, null, CancellationToken.None);
        }
        if (category is null) issues.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Index_OrdersTheAdminReporterDropdownAlphabetically()
    {
        var adminId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        issues.GetDistinctReportersAsync(Arg.Any<CancellationToken>()).Returns(
            new List<DistinctReporterRow>
            {
                new(Guid.NewGuid(), "Zoe", 2), new(Guid.NewGuid(), "Alice", 1),
            });
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(adminId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = adminId }, [], [], null));
        var controller = new IssuesController(issues, Substitute.For<IAuthorizationService>(), users,
            new IssueSectionRouting([]), Substitute.For<IStringLocalizer<IssuesResource>>().AddFormatting(),
            NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, adminId.ToString()), new Claim(ClaimTypes.Role, RoleNames.Admin)],
                        "test")),
                },
            },
        };

        var result = await controller.Index(null, null, null, null, null, null);

        var model = Assert.IsType<IssuePageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(["Alice", "Zoe"], model.Reporters.Select(r => r.DisplayName), StringComparer.Ordinal);
        Assert.Equal([1, 2], model.Reporters.Select(r => r.Count));
    }

    [HumansTheory]
    [InlineData("Open", new[] { IssueStatus.Triage, IssueStatus.Open, IssueStatus.InProgress })]
    [InlineData("Closed", new[] { IssueStatus.Resolved, IssueStatus.WontFix, IssueStatus.Duplicate })]
    public async Task Index_OpenOrClosedView_FiltersByTerminalStatus(string view, IssueStatus[] expected)
    {
        var userId = Guid.NewGuid();
        var issues = Substitute.For<IIssuesService>();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = userId }, [], [], null));
        var controller = new IssuesController(issues, Substitute.For<IAuthorizationService>(), users,
            new IssueSectionRouting([]), Substitute.For<IStringLocalizer<IssuesResource>>().AddFormatting(),
            NullLogger<IssuesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
                },
            },
        };

        await controller.Index(Enum.Parse<IssueViewMode>(view), null, null, null, null, null);

        await issues.Received(1).GetIssueListAsync(
            Arg.Is<IssueListFilter>(f => f.Statuses != null && f.Statuses.SequenceEqual(expected)),
            Arg.Any<CancellationToken>());
    }
}
