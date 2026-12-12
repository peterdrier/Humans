using Humans.Finance.Contracts;
using Humans.Shifts.Contracts;
using Humans.Surveys.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Controllers;
using Humans.Users.Contracts;
using System.Reflection;
using AwesomeAssertions;
using Humans.Web.Controllers;
using Humans.Web.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Humans.Web.Tests.Authorization;

/// <summary>Catches authorization attributes removed or changed on critical actions.</summary>
public class EndpointAuthorizationTests
{
    /// <summary>
    /// Found by the runtime's own section discovery: <c>GetReferencedAssemblies()</c> returns no sections, since Shell
    /// names no type in them. <see cref="AssertNonEmpty"/> because a sweep over nothing passes silently.
    /// </summary>
    private static IReadOnlyList<Type> AllControllerTypes(bool includeApiControllers = false)
    {
        var baseType = includeApiControllers ? typeof(ControllerBase) : typeof(Controller);
        var controllers = new[] { typeof(HomeController).Assembly }
            .Concat(SectionDiscoveryExtensions.SectionAssemblies())
            .SelectMany(a => a.GetTypes())
            .Where(t => baseType.IsAssignableFrom(t) && !t.IsAbstract)
            .ToList();

        AssertNonEmpty(controllers);
        return controllers;
    }

    /// <summary>Section controllers are internal; throws on a miss so a critical endpoint can't drop out silently.</summary>
    private static Type SectionType(string fullName) =>
        SectionDiscoveryExtensions.SectionAssemblies()
            .Select(a => a.GetType(fullName, throwOnError: false))
            .FirstOrDefault(t => t is not null)
        ?? throw new InvalidOperationException(
            $"{fullName} not found in any section assembly — did the section move or rename it?");

    private static void AssertNonEmpty(IReadOnlyCollection<Type> controllers) =>
        controllers.Should().HaveCountGreaterThan(
            50,
            "these sweeps are the repo-wide safety net for missing [Authorize] / " +
            "[ValidateAntiForgeryToken]; an anchor that resolves to few or no controllers " +
            "makes them pass vacuously");

    public static TheoryData<Type, string?, string> CriticalEndpointPolicies => new()
    {
        { typeof(UsersAdminController), "PurgeHuman", "AdminOnly" },
        { typeof(UsersAdminController), "RequestDeletionOnBehalf", "AdminOnly" },
        { SectionType("Humans.Debug.Controllers.DebugController"), "Logs", "BoardOrAdmin" },
        { SectionType("Humans.Debug.Controllers.DebugController"), "Configuration", "BoardOrAdmin" },
        { SectionType("Humans.Debug.Controllers.DebugController"), "DbStats", "BoardOrAdmin" },
        { SectionType("Humans.Debug.Controllers.DebugController"), "CacheStats", "BoardOrAdmin" },
        { SectionType("Humans.MailingList.Controllers.MailingListAdminController"), null, "AdminOnly" },
        { typeof(UsersAdminAccountMergesController), null, "AdminOnly" },
        { typeof(UsersAdminErasedAddressesController), null, "AdminOnly" },
        { SectionType("Humans.Email.Controllers.EmailController"), null, "AdminOnly" },
        { typeof(AdminController), "Index", "AnyAdminRole" },
        { SectionType("Humans.Audit.Controllers.AuditController"), "Index", "BoardOrAdmin" },
        { SectionType("Humans.Monitor.Controllers.MonitorController"), "CheckDriveActivity", "AdminOnly" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "Resource", "BoardOrAdmin" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "Human", UsersPolicies.Read },
        { SectionType("Humans.Google.Controllers.GoogleController"), "UpdateSyncSetting", "AdminOnly" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "SyncSystemTeams", "AdminOnly" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "SyncResults", "AdminOnly" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "CheckGroupSettings", "AdminOnly" },
        { SectionType("Humans.Google.Controllers.GoogleController"), "GroupSettingsResults", "AdminOnly" },
        { SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), null, "ReviewQueueAccess" },
        { SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), "Clear", "ConsentAdminBoardOrAdmin" },
        { SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), "Flag", "ConsentAdminBoardOrAdmin" },
        { SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), "Reject", "ConsentAdminBoardOrAdmin" },
        { SectionType("Humans.Budget.Controllers.BudgetAdminController"), null, FinancePolicies.Read },
        { SectionType("Humans.Scanner.Controllers.ScannerController"), null, "ScannerAccess" },
        { SectionType("Humans.Tickets.Controllers.TicketsOnsiteAdminController"), null, "ScannerAccess" },
        { SectionType("Humans.Tickets.Controllers.TicketsGateAdminController"), null, TicketsPolicies.Read },
        { SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), null, ShiftsPolicies.DepartmentRead },
        { SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), "SearchVolunteers", ShiftsPolicies.Manage },
        { SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), "Voluntell", ShiftsPolicies.Manage },
        { SectionType("Humans.Shifts.Controllers.ShiftCopyAdminController"), null, "AdminOnly" },
        { SectionType("Humans.Email.Controllers.MemberOutboxController"), "AdminOutbox", UsersPolicies.Read },
        { SectionType("Humans.Users.Controllers.ProfileViewController"), "RevealMedical", UsersPolicies.MedicalDataViewer },
        { SectionType("Humans.Tickets.Controllers.TicketController"), "ExportDonations", "AdminOnly" },
        { SectionType("Humans.LowIncome.Controllers.LowIncomeAdminController"), null, "AdminOnly" },
        { SectionType("Humans.Preapprovals.Controllers.PreapprovalsAdminController"), "New", FinancePolicies.Manage },
        { SectionType("Humans.Settings.Controllers.SettingsAdminController"), null, "AdminOnly" },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "Approve", SurveysPolicies.Manage },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "Reject", SurveysPolicies.Manage },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "Open", SurveysPolicies.Manage },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "Close", SurveysPolicies.Manage },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "SendInvites", SurveysPolicies.Manage },
        { SectionType("Humans.Surveys.Controllers.SurveyAdminController"), "RankedAvailability", SurveysPolicies.Manage },
        { SectionType("Humans.Finance.Controllers.FinanceController"), null, FinancePolicies.Read },
        { SectionType("Humans.Finance.Controllers.FinanceController"), "SupplierRecon", FinancePolicies.Read },
        { SectionType("Humans.Finance.Controllers.FinanceController"), "StripeRecon", FinancePolicies.Read },
        { SectionType("Humans.Finance.Controllers.FinanceController"), "RunCreditorLinkCheck", FinancePolicies.Manage },
        { SectionType("Humans.Finance.Controllers.PaymentDetailsAdminController"), null, "AdminOnly" },
    };

    [HumansTheory]
    [MemberData(nameof(CriticalEndpointPolicies))]
    public void CriticalEndpoints_Each_RequiresExpectedPolicy(Type controllerType, string? actionName, string expectedPolicy)
    {
        AssertHasPolicy(controllerType, actionName, expectedPolicy);
    }

    // Any admin-shaped role lands on the shell; sidebar items filter per item.
    [HumansFact]
    public void AdminController_Index_RequiresAnyAdminRolePolicy()
    {
        AssertHasPolicy(typeof(AdminController), "Index", "AnyAdminRole");
    }

    [HumansTheory]
    [InlineData("UpdateSyncSetting")]
    [InlineData("SyncSystemTeams")]
    [InlineData("SyncResults")]
    [InlineData("ActivityLog")]
    [InlineData("CheckGroupSettings")]
    [InlineData("GroupSettingsResults")]
    public void GoogleAdminEndpoint_RequiresAdminPolicy(string actionName)
    {
        AssertHasPolicy(SectionType("Humans.Google.Controllers.GoogleController"), actionName, "AdminOnly");
    }

    [HumansFact]
    public void ConsentReviewQueueController_RequiresReviewQueueAccess()
    {
        AssertHasPolicy(SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), null, "ReviewQueueAccess");
    }

    [HumansTheory]
    [InlineData("Clear")]
    [InlineData("Flag")]
    [InlineData("Reject")]
    public void ConsentReviewQueueActions_RequireConsentAdminBoardOrAdmin(string actionName)
    {
        AssertHasPolicy(SectionType("Humans.Consent.Controllers.ConsentReviewQueueController"), actionName, "ConsentAdminBoardOrAdmin");
    }

    [HumansFact]
    public void BudgetAdminController_RequiresFinanceRead()
    {
        AssertHasPolicy(SectionType("Humans.Budget.Controllers.BudgetAdminController"), null, FinancePolicies.Read);
    }

    // Page entry uses the wider policy so any coordinator can land; Voluntell and SearchVolunteers narrow it per action.
    [HumansFact]
    public void ShiftDashboardController_RequiresShiftsDepartmentRead()
    {
        AssertHasPolicy(SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), null, ShiftsPolicies.DepartmentRead);
    }

    [HumansFact]
    public void ShiftDashboardController_SearchVolunteers_RequiresShiftsManage()
    {
        AssertHasPolicy(SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), "SearchVolunteers", ShiftsPolicies.Manage);
    }

    [HumansFact]
    public void ShiftDashboardController_Voluntell_RequiresShiftsManage()
    {
        AssertHasPolicy(SectionType("Humans.Shifts.Controllers.ShiftDashboardController"), "Voluntell", ShiftsPolicies.Manage);
    }

    [HumansFact]
    public void AllPostActions_HaveAntiForgeryValidation()
    {
        var controllerTypes = AllControllerTypes();

        var violations = new List<string>();

        foreach (var controller in controllerTypes)
        {
            var hasControllerLevelAutoValidation = controller.GetCustomAttribute<AutoValidateAntiforgeryTokenAttribute>() != null;
            var hasControllerLevelValidation = controller.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() != null;

            if (hasControllerLevelAutoValidation || hasControllerLevelValidation)
                continue;

            var postActions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null);

            foreach (var action in postActions)
            {
                var hasActionValidation = action.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() != null;
                var hasIgnoreValidation = action.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>() != null;

                if (!hasActionValidation && !hasIgnoreValidation)
                {
                    violations.Add($"{controller.Name}.{action.Name}");
                }
            }
        }

        violations.Should().BeEmpty(
            "all POST actions should have [ValidateAntiForgeryToken] or [AutoValidateAntiforgeryToken] at controller level. Violations: " +
            string.Join(", ", violations));
    }

    // The fallback policy already denies anonymous requests at runtime; this keeps the choice visible in source.
    [HumansFact]
    public void AllControllerActions_HaveAuthorizeOrAllowAnonymous()
    {
        var controllerTypes = AllControllerTypes(includeApiControllers: true);

        var violations = new List<string>();

        foreach (var controller in controllerTypes)
        {
            var hasControllerAuth = controller.IsDefined(typeof(AuthorizeAttribute), inherit: true);
            var hasControllerAllowAnon = controller.GetCustomAttribute<AllowAnonymousAttribute>() != null;

            if (hasControllerAuth || hasControllerAllowAnon)
                continue;

            var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<HttpGetAttribute>() != null ||
                            m.GetCustomAttribute<HttpPostAttribute>() != null ||
                            m.GetCustomAttribute<HttpPutAttribute>() != null ||
                            m.GetCustomAttribute<HttpDeleteAttribute>() != null ||
                            m.GetCustomAttribute<RouteAttribute>() != null);

            foreach (var action in actions)
            {
                var hasActionAuth = action.GetCustomAttribute<AuthorizeAttribute>(inherit: false) != null;
                var hasActionAllowAnon = action.GetCustomAttribute<AllowAnonymousAttribute>() != null;

                if (!hasActionAuth && !hasActionAllowAnon)
                {
                    violations.Add($"{controller.Name}.{action.Name}");
                }
            }
        }

        violations.Should().BeEmpty(
            "every controller action must carry [Authorize] or [AllowAnonymous], itself or on its class. " +
            "Unprotected: " + string.Join(", ", violations));
    }

    // The whole anonymous surface, in one place: a new public page or API is a deliberate addition here.
    [HumansFact]
    public void AnonymousControllers_AreExplicitlyAllowlisted()
    {
        var allowlist = new HashSet<string>(StringComparer.Ordinal)
        {
            "AccountController",
            "LanguageController",
            "TimezoneApiController",
            "FileStatsApiController",
            "DevLoginController",
            "UnsubscribeController",
            "TourController",
            "WelcomeController",
            "LegalController",
            "SurveyController",
            "StoreStripeWebhookController",
            "BoxOfficeStripeWebhookController",
            "HiEventsWebhookController",
            "PretixWebhookController",
            "CampApiController",
            // API-key authenticated by BackdoorApiKeyAuthFilter, which runs after endpoint authorization.
            "BackdoorAgentController",
            "BackdoorFinanceController",
            "BackdoorIssuesController",
            "BackdoorLogsController",
            "BackdoorNotificationsController",
            "BackdoorStoreController",
            "BackdoorSurveysController",
            "BackdoorTasksController",
        };

        var anonymous = AllControllerTypes(includeApiControllers: true)
            .Where(t => t.GetCustomAttribute<AllowAnonymousAttribute>() != null)
            .Select(t => t.Name)
            .ToList();

        anonymous.Should().BeSubsetOf(allowlist,
            "a class-level [AllowAnonymous] opens every action on the controller; list it here on purpose");
        allowlist.Should().BeSubsetOf(anonymous, "drop controllers from this list when they stop being anonymous");
    }

    [HumansFact]
    public void AnonymousActions_AreExplicitlyAllowlisted()
    {
        var allowlist = new HashSet<string>(StringComparer.Ordinal)
        {
            "HomeController.Index",
            "HomeController.Privacy",
            "HomeController.Error",
            "AboutController.Index",
            "AboutController.Logos",
            "AboutController.Accessibility",
            "GuestAccountController.CommunicationPreferences",
            "GuestAccountController.UpdatePreference",
            "TeamController.Index",
            "TeamController.Details",
            "TeamController.Tree",
            "CampController.Index",
            "CampController.Details",
            "CampController.SeasonDetails",
            "FreeCampingController.Index", // Public guide only. The directory requires a signed-in viewer.
            "DebugController.DbVersion",
            "GuideController.Index",
            "GuideController.Document",
            "ProfileEmailsController.VerifyEmail",
            "ProfileViewController.Picture",
            "ProfileViewController.PublicPopover",
            "EventsApiController.GetEvents",
            "EventsApiController.GetEvent",
            "EventsApiController.GetBarrios",
            "EventsApiController.GetBarrio",
            "EventsApiController.GetCategories",
            "ICalFeedApiController.GetFeed",
            // The ticket email's QR image: mail clients fetch it signed out. Renders only a token Humans minted.
            "TicketCodeController.Code",
            // The signed-out way into buying a ticket: public prices and a sign-in link; Index only redirects there.
            "TicketBuyController.Index",
            "TicketBuyController.Public",
            "TicketBuyController.SendLink",
            // What a browser sees at the MCP address: instructions only, no data.
            "BackdoorController.McpAddress",
        };

        var controllerTypes = AllControllerTypes(includeApiControllers: true)
            .Where(t => t.GetCustomAttribute<AllowAnonymousAttribute>() == null);

        var violations = new List<string>();

        foreach (var controller in controllerTypes)
        {
            var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null);

            foreach (var action in actions)
            {
                var key = $"{controller.Name}.{action.Name}";
                if (!allowlist.Contains(key))
                {
                    violations.Add(key);
                }
            }
        }

        violations.Should().BeEmpty(
            "an action-level [AllowAnonymous] must be allowlisted in this test. " +
            "New anonymous endpoints: " + string.Join(", ", violations));
    }

    private static void AssertHasPolicy(Type controllerType, string? actionName, string expectedPolicy)
    {
        AuthorizeAttribute? attr;

        if (actionName is null)
        {
            attr = controllerType.GetCustomAttribute<AuthorizeAttribute>(inherit: false);
        }
        else
        {
            var methods = controllerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => string.Equals(m.Name, actionName, StringComparison.Ordinal))
                .ToList();

            methods.Should().NotBeEmpty($"action '{actionName}' should exist on {controllerType.Name}");

            attr = methods
                .Select(m => m.GetCustomAttribute<AuthorizeAttribute>(inherit: false))
                .FirstOrDefault(a => a is not null);

            attr ??= controllerType.GetCustomAttribute<AuthorizeAttribute>(inherit: false);
        }

        attr.Should().NotBeNull(
            $"{controllerType.Name}{(actionName is not null ? "." + actionName : "")} should have [Authorize]");
        attr.Policy.Should().Be(expectedPolicy,
            $"{controllerType.Name}{(actionName is not null ? "." + actionName : "")} should have Policy='{expectedPolicy}'");
    }

}
