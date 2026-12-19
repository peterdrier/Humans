using System.Reflection;
using System.Security.Claims;
using Humans.Web.Extensions;
using Humans.Base.Attributes;
using Humans.Base.Constants;
using Humans.Web.Authorization;
using Humans.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NSubstitute;
using Xunit;
using Humans.Users.Contracts;
using Humans.Users.Controllers;

namespace Humans.Web.Tests.Authorization;

/// <summary>
/// Only <see cref="UserState.Active"/> reaches a non-exempt controller; Bare and unseeded go to onboarding,
/// DeletePending to cancel-deletion, and the walled states to the account-status page.
/// </summary>
public class MembershipRequiredFilterTests
{

    // Section controllers are internal, so they are resolved by name; a miss throws rather than dropping a row.
    private static readonly Type OnboardingWidgetControllerType =
        SectionDiscoveryExtensions.SectionAssemblies()
            .Select(a => a.GetType("Humans.Onboarding.Controllers.OnboardingWidgetController", throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException(
            "Humans.Onboarding.Controllers.OnboardingWidgetController not found in any section assembly.");
    private static readonly Type MemberOutboxControllerType =
        SectionDiscoveryExtensions.SectionAssemblies()
            .Select(a => a.GetType("Humans.Email.Controllers.MemberOutboxController", throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException(
            "Humans.Email.Controllers.MemberOutboxController not found in any section assembly.");
    private static readonly Type CommunicationPreferencesControllerType =
        SectionDiscoveryExtensions.SectionAssemblies()
            .Select(a => a.GetType("Humans.Email.Controllers.CommunicationPreferencesController", throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException(
            "Humans.Email.Controllers.CommunicationPreferencesController not found in any section assembly.");
    private static readonly Type MemberDataControllerType = GdprControllerType("MemberDataController");
    private static readonly Type UserControllerType = GdprControllerType("UserController");
    private static readonly Type MyDataControllerType = SectionControllerType("Humans.Consent", "MyDataController");
    private static readonly Type CantinaProfileControllerType = SectionControllerType("Humans.Cantina", "CantinaProfileController");
    private static readonly Type TicketParticipationControllerType = SectionControllerType("Humans.Tickets", "TicketParticipationController");
    private static readonly Type WorkspaceIdentityControllerType = SectionControllerType("Humans.Google", "WorkspaceIdentityController");

    private static Type GdprControllerType(string name) => SectionControllerType("Humans.Gdpr", name);

    private static Type SectionControllerType(string ns, string name) =>
        SectionDiscoveryExtensions.SectionAssemblies()
            .Select(a => a.GetType($"{ns}.Controllers.{name}", throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException($"{ns}.Controllers.{name} not found in any section assembly.");
    [HumansFact]
    public async Task OnAuthorization_ActiveUser_ReachesController()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: UserState.Active);

        Assert.True(nextCalled, "Active users must reach the app");
        Assert.Null(result);
    }

    [HumansFact]
    public async Task OnAuthorization_BareUser_RoutesToOnboarding()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: UserState.Bare);

        Assert.False(nextCalled);
        AssertRedirect(result, "Index", "OnboardingWidget");
    }

    [HumansFact]
    public async Task OnAuthorization_NullState_RoutesToOnboarding()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: null);

        Assert.False(nextCalled);
        AssertRedirect(result, "Index", "OnboardingWidget");
    }

    [HumansFact]
    public async Task OnAuthorization_DeletePending_RoutesToCancelDeletion()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: UserState.DeletePending);

        Assert.False(nextCalled);
        AssertRedirect(result, "Deletion", "User");
    }

    [HumansTheory]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task OnAuthorization_WalledState_RoutesToStatusPage(UserState state)
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: state);

        Assert.False(nextCalled);
        AssertRedirect(result, "Status", "User");
    }

    [HumansFact]
    public async Task OnAuthorization_OnboardingController_PassesInactive()
    {
        var (result, nextCalled) = await RunAsync("OnboardingWidget", "Names", state: UserState.Bare);

        Assert.True(nextCalled, "the onboarding surface is the Bare landing target and must not redirect");
        Assert.Null(result);
    }

    [HumansTheory]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.Suspended)]
    public async Task OnAuthorization_IssueReporting_PassesInactive(UserState state)
    {
        var (result, nextCalled) = await RunAsync("Issues", "Submit", state: state);

        Assert.True(nextCalled, "Issues replaced Feedback as the only in-app report path — a user "
                                + "stuck in onboarding or on the status wall must still reach it");
        Assert.Null(result);
    }

    [HumansTheory]
    [InlineData("Index")]
    [InlineData("Components")]
    [InlineData("ApproveTableDemoRow")]
    [InlineData("ScreenRules")]
    [InlineData("DateFormats")]
    [InlineData("Translations")]
    public async Task OnActionExecution_NamelessUser_ReachesDevelopmentReference(string action)
    {
        var controller = SectionControllerType("Humans.Development", "DevelopmentController");
        var method = controller.GetMethod(action);
        Assert.NotNull(method);

        var (result, nextCalled) = await RunAsync(
            "Development", action, UserState.Bare,
            actionMethod: method, nameGateHasNames: false);

        Assert.True(nextCalled);
        Assert.Null(result);
    }

    [HumansTheory]
    [InlineData("Development", "Unlisted")]
    [InlineData("DevSeed", "RunDemo")]
    public async Task OnActionExecution_NamelessUser_RedirectsOtherDevelopmentActions(string controller, string action)
    {
        var (result, nextCalled) = await RunAsync(
            controller, action, UserState.Bare, role: RoleNames.Admin, nameGateHasNames: false);

        Assert.False(nextCalled);
        AssertRedirect(result, "Names", "OnboardingWidget");
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task OnActionExecution_TerminalAccount_RoutesReferenceToStatus(UserState state)
    {
        var (result, nextCalled) = await RunAsync(
            "Development", "Index", state,
            actionMethod: SectionControllerType("Humans.Development", "DevelopmentController").GetMethod("Index"),
            nameGateHasNames: false);

        Assert.False(nextCalled);
        AssertRedirect(result, "Status", "User");
    }

    [HumansFact]
    public async Task OnAuthorization_RoleHolder_StillStateRouted()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: UserState.Bare, role: RoleNames.Admin);

        Assert.False(nextCalled);
        AssertRedirect(result, "Index", "OnboardingWidget");
    }

    [HumansTheory]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.DeletePending)]
    public async Task OnAuthorization_InactiveUser_KeepsSelfService(UserState state)
    {
        // The global filter sees the controller identity, whichever section's URL serves the action.
        foreach (var (type, action) in new[]
        {
            (typeof(ProfileController), nameof(ProfileController.Index)),
            (typeof(ProfileController), nameof(ProfileController.Me)),
            (typeof(ProfileController), nameof(ProfileController.Edit)),
            (TicketParticipationControllerType, "DeclareNotAttending"),
            (TicketParticipationControllerType, "UndoNotAttending"),
            (MemberOutboxControllerType, "MyOutbox"),
            (MyDataControllerType, "Index"),
            (typeof(ProfileController), nameof(ProfileController.Medical)),
            (CantinaProfileControllerType, "Dietary"),
            (CommunicationPreferencesControllerType, "Index"),
            (CommunicationPreferencesControllerType, "UpdatePreference"),
            (MemberDataControllerType, "DownloadData"),
            (MemberDataControllerType, "RequestDeletion"),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.Emails)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.AddEmail)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.SetPrimary)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.SetEmailVisibility)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.DeleteEmail)),
            (WorkspaceIdentityControllerType, "Set"),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.ClearPrimary)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.Link)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.Unlink)),
            (typeof(ProfileEmailsController), nameof(ProfileEmailsController.UnlinkLinkedAccount)),
            (typeof(UserEmailConfirmationController), nameof(UserEmailConfirmationController.Confirm)),
            (typeof(UserEmailConfirmationController), nameof(UserEmailConfirmationController.ConfirmAddress)),
            (typeof(UserEmailConfirmationController), nameof(UserEmailConfirmationController.Merge)),
        })
        {
            foreach (var method in type.GetMethods().Where(m => string.Equals(m.Name, action, StringComparison.Ordinal)))
            {
                var (result, nextCalled) = await RunAsync(
                    type.Name[..^"Controller".Length], action, state, actionMethod: method);
                Assert.True(nextCalled, $"{state} must still reach {type.Name}.{action}");
                Assert.Null(result);
            }
        }
    }

    [HumansTheory]
    [InlineData(UserState.Deleted, false)]
    [InlineData(UserState.Deleted, true)]
    [InlineData(UserState.Merged, false)]
    [InlineData(UserState.Merged, true)]
    public async Task OnAuthorization_TerminalAccount_LosesRecoveryExemptions(UserState state, bool hasNames)
    {
        // Both filters in registered order: anonymization clears names, and must never send a tombstone back
        // through the onboarding form.
        foreach (var type in new[]
        {
            typeof(ProfileController), typeof(ProfileEmailsController), typeof(UserEmailConfirmationController),
            OnboardingWidgetControllerType, UserControllerType, MemberOutboxControllerType,
            MemberDataControllerType, MyDataControllerType, CantinaProfileControllerType,
            CommunicationPreferencesControllerType,
        })
        {
            var methods = type.GetMethods().Where(m => m.DeclaringType == type
                && !m.IsDefined(typeof(AllowAnonymousAttribute), true)
                && !(type == UserControllerType && string.Equals(m.Name, "Status", StringComparison.Ordinal)));
            foreach (var method in methods)
            {
                var (result, nextCalled) = await RunAsync(
                    type.Name[..^"Controller".Length], method.Name, state,
                    role: RoleNames.Admin, actionMethod: method, nameGateHasNames: hasNames);

                Assert.False(nextCalled, $"{state} must not reach {method}");
                AssertRedirect(result, "Status", "User");
            }
        }
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task OnAuthorization_TerminalAccount_ReachesStatusRoutes(UserState state)
    {
        foreach (var (controller, action) in new[]
        {
            ("User", "Status"),
            ("Account", nameof(AccountController.Logout)),
            ("Language", nameof(LanguageController.SetLanguage)),
            ("ProfileView", nameof(ProfileViewController.PublicPopover)),
        })
        {
            var (result, nextCalled) = await RunAsync(
                controller, action, state, nameGateHasNames: false);

            Assert.True(nextCalled, $"{state} must still reach {controller}.{action}");
            Assert.Null(result);
        }
    }

    [HumansTheory]
    [InlineData(UserState.Bare, "Index", "OnboardingWidget")]
    [InlineData(UserState.Suspended, "Status", "User")]
    [InlineData(UserState.AdminSuspended, "Status", "User")]
    [InlineData(UserState.Rejected, "Status", "User")]
    [InlineData(UserState.Deleted, "Status", "User")]
    [InlineData(UserState.Merged, "Status", "User")]
    [InlineData(UserState.DeletePending, "Deletion", "User")]
    public Task OnAuthorization_InactiveUser_BlocksOthersEmailAdmin(
        UserState state, string redirectAction, string redirectController) =>
        AssertBlocksAsync(AdminEmailActions(), state, redirectAction, redirectController);

    [HumansTheory]
    [InlineData(UserState.Bare, "Index", "OnboardingWidget")]
    [InlineData(UserState.Suspended, "Status", "User")]
    [InlineData(UserState.AdminSuspended, "Status", "User")]
    [InlineData(UserState.Rejected, "Status", "User")]
    [InlineData(UserState.Deleted, "Status", "User")]
    [InlineData(UserState.Merged, "Status", "User")]
    [InlineData(UserState.DeletePending, "Deletion", "User")]
    public Task OnAuthorization_InactiveUser_BlocksOthersProfiles(
        UserState state, string redirectAction, string redirectController) =>
        AssertBlocksAsync(ProfileViewActions(), state, redirectAction, redirectController);

    private static List<System.Reflection.MethodInfo> AdminEmailActions() =>
        [.. typeof(ProfileEmailsController).GetMethods().Where(m => m.Name.StartsWith("Admin", StringComparison.Ordinal))];

    private static List<System.Reflection.MethodInfo> ProfileViewActions() =>
        [.. typeof(ProfileViewController).GetMethods()
            .Where(m => m.DeclaringType == typeof(ProfileViewController)
                && !m.IsDefined(typeof(AllowAnonymousAttribute), true))];

    private async Task AssertBlocksAsync(
        List<System.Reflection.MethodInfo> actions, UserState state, string redirectAction, string redirectController)
    {
        Assert.NotEmpty(actions);

        foreach (var method in actions)
            foreach (var role in new[] { null, RoleNames.Admin, UsersRoles.UsersAdmin, RoleNames.Board })
            {
                var (result, nextCalled) = await RunAsync(
                    method.DeclaringType!.Name[..^"Controller".Length], method.Name, state,
                    role: role, actionMethod: method);

                Assert.False(nextCalled, $"{state} ({role ?? "member"}) must not reach {method}");
                AssertRedirect(result, redirectAction, redirectController);
            }
    }

    [HumansFact]
    public async Task OnAuthorization_ActiveUser_ReachesProfileAuthorization()
    {
        foreach (var method in typeof(ProfileEmailsController).GetMethods()
            .Where(m => m.Name.StartsWith("Admin", StringComparison.Ordinal))
            .Concat(typeof(ProfileViewController).GetMethods()
                .Where(m => m.DeclaringType == typeof(ProfileViewController)
                    && !m.IsDefined(typeof(AllowAnonymousAttribute), true))))
        {
            var (result, nextCalled) = await RunAsync(
                method.DeclaringType!.Name[..^"Controller".Length], method.Name,
                UserState.Active, actionMethod: method);

            Assert.True(nextCalled, $"Active users must reach {method}'s role/ownership checks");
            Assert.Null(result);
        }
    }

    [HumansTheory]
    [InlineData("ProfileView", nameof(ProfileViewController.Picture))]
    [InlineData("ProfileView", nameof(ProfileViewController.PublicPopover))]
    public async Task OnAuthorization_Suspended_ReachesPublicProfile(string controller, string action)
    {
        var (result, nextCalled) = await RunAsync(controller, action, UserState.AdminSuspended);

        Assert.True(nextCalled);
        Assert.Null(result);
    }

    [HumansFact]
    public async Task OnAuthorization_Anonymous_PassesThrough()
    {
        var (result, nextCalled) = await RunAsync("Home", "Index", state: null, authenticated: false);

        Assert.True(nextCalled);
        Assert.Null(result);
    }

    /// <summary>An action's own allowance wins over its controller's, in both directions.</summary>
    [HumansTheory]
    [InlineData(UserState.Bare, typeof(AllowedController), nameof(AllowedController.Plain), true)]
    [InlineData(UserState.Deleted, typeof(AllowedController), nameof(AllowedController.Plain), false)]
    [InlineData(UserState.Deleted, typeof(AllowedController), nameof(AllowedController.Wall), true)]
    [InlineData(UserState.Bare, typeof(GatedController), nameof(GatedController.Plain), false)]
    [InlineData(UserState.Bare, typeof(GatedController), nameof(GatedController.Allowed), true)]
    public async Task OnAuthorization_ExemptAttribute_OpensGate(
        UserState state, Type type, string action, bool expectPass)
    {
        var (result, nextCalled) = await RunAsync(
            "Stub", action, state, controllerType: type, actionMethod: type.GetMethod(action));

        Assert.Equal(expectPass, nextCalled);
        Assert.Equal(expectPass, result is null);
    }

    [AllowBeforeActiveMembership]
    private sealed class AllowedController : Controller
    {
        public IActionResult Plain() => Ok();

        [AllowBeforeActiveMembership(Terminal = true)]
        public IActionResult Wall() => Ok();
    }

    private sealed class GatedController : Controller
    {
        public IActionResult Plain() => Ok();

        [AllowBeforeActiveMembership]
        public IActionResult Allowed() => Ok();
    }

    private static async Task<(IActionResult? Result, bool NextCalled)> RunAsync(
        string controllerName,
        string actionName,
        UserState? state,
        bool authenticated = true,
        string? role = null,
        string authenticationType = "test",
        MethodInfo? actionMethod = null,
        bool? nameGateHasNames = null,
        Type? controllerType = null)
    {
        var sut = new MembershipRequiredFilter();
        var ctx = BuildExecutingContext(controllerName, actionName, authenticated, state, role, authenticationType, actionMethod, controllerType);
        var nextCalled = false;

        Task<ActionExecutedContext> ExecuteActionAsync()
        {
            nextCalled = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        }

        if (nameGateHasNames is { } hasNames)
        {
            var users = Substitute.For<IUserService>();
            var info = UserInfo.Create(
                new User
                {
                    Id = Guid.NewGuid(),
                    State = state!.Value,
                    BurnerName = hasNames ? "Member" : "",
                    FirstName = "Deleted",
                    LastName = "User",
                },
                [], [], UserFixtures.Profile());
            users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(info);
            var nameFilter = new NameRequiredFilter(users);
            await nameFilter.OnActionExecutionAsync(ctx, async () =>
            {
                await sut.OnActionExecutionAsync(ctx, ExecuteActionAsync);
                return null!;
            });
        }
        else
        {
            await sut.OnActionExecutionAsync(ctx, ExecuteActionAsync);
        }

        return (ctx.Result, nextCalled);
    }

    /// <summary>
    /// A Backdoor API key skips claims transformation, so it carries no state claim. Its controllers are
    /// <c>[AllowAnonymous]</c>, which is what keeps the gate from redirecting a JSON client to onboarding.
    /// </summary>
    [HumansFact]
    public async Task OnAuthorization_BackdoorKey_ReachesBackdoor()
    {
        var (result, nextCalled) = await RunAsync(
            "BackdoorNotifications", "Get", state: null, authenticationType: "BackdoorApiKey");

        Assert.True(nextCalled, "Machine requests must not be routed to onboarding");
        Assert.Null(result);
    }

    private static void AssertRedirect(IActionResult? result, string action, string controller)
    {
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(action, redirect.ActionName);
        Assert.Equal(controller, redirect.ControllerName);
    }

    private static ActionExecutingContext BuildExecutingContext(
        string controllerName,
        string actionName,
        bool authenticated,
        UserState? state,
        string? role,
        string authenticationType,
        MethodInfo? actionMethod,
        Type? explicitControllerType)
    {
        ClaimsIdentity identity;
        if (authenticated)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) };
            if (state is { } s)
            {
                claims.Add(new Claim(SystemRoleClaimsTransformation.UserStateClaimType, s.ToString()));
            }
            if (role is not null)
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }
            identity = new ClaimsIdentity(claims, authenticationType);
        }
        else
        {
            identity = new ClaimsIdentity();
        }

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(identity),
        };

        // The real controller type: the gate reads [AllowAnonymous] and [AllowBeforeActiveMembership] off it.
        var controllerType = explicitControllerType ?? controllerName switch
        {
            "Profile" => typeof(ProfileController),
            "ProfileEmails" => typeof(ProfileEmailsController),
            "ProfileView" => typeof(ProfileViewController),
            "Account" => typeof(AccountController),
            "Language" => typeof(LanguageController),
            "Home" => typeof(HomeController),
            _ => SectionDiscoveryExtensions.SectionAssemblies()
                .SelectMany(a => a.GetTypes())
                .Single(t => string.Equals(t.Name, controllerName + "Controller", StringComparison.Ordinal)),
        };
        var actionDescriptor = new ControllerActionDescriptor
        {
            ControllerName = controllerName,
            ActionName = actionName,
            ControllerTypeInfo = controllerType.GetTypeInfo(),
            MethodInfo = actionMethod ?? controllerType.GetMethods()
                .FirstOrDefault(m => string.Equals(m.Name, actionName, StringComparison.Ordinal))
                ?? typeof(MembershipRequiredFilterTests).GetMethod(nameof(BuildExecutingContext),
                    BindingFlags.NonPublic | BindingFlags.Static)!,
        };

        var actionContext = new ActionContext(
            http,
            new RouteData(),
            actionDescriptor);

        // The filter only reads ControllerContext.ActionDescriptor.ControllerName.
        var stubController = new StubController
        {
            ControllerContext = new ControllerContext(actionContext),
        };

        return new ActionExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            new Dictionary<string, object?>(StringComparer.Ordinal),
            controller: stubController);
    }

    private sealed class StubController : Controller;
}
