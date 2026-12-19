using Humans.Base.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Localization;

/// <summary>
/// Whether a page is expected to be localized (member/anonymous facing) or English-only
/// (role/admin gated). Derived from each endpoint's real authorization metadata.
/// </summary>
internal enum Audience
{
    /// <summary>Anonymous, or gated only by <see cref="PolicyNames.AppAccess"/> — should be localized.</summary>
    Public,

    /// <summary>Role- or admin-policy gated — should stay English-only.</summary>
    Restricted,
}

/// <summary><paramref name="IsFile"/> marks a file or image fixture, never counted as a translated page.</summary>
internal sealed record RouteCandidate(string Url, Audience Audience, string Controller, string Action,
    string Actor, string? Template = null, bool IsFile = false);

/// <summary>
/// The crawlable GET pages, built from the MVC action descriptors so the inventory and the public/admin split are
/// authoritative. Routes that need seed data are reported as gaps.
/// </summary>
internal static class SweepRouteCatalog
{
    // Dev tooling, not member pages: a GET is noise, and a GET to a seeder could mutate state.
    private static readonly HashSet<string> ExcludedControllers = new(StringComparer.OrdinalIgnoreCase)
    {
        "DevLogin", "DevSeed",
    };

    public static SweepCatalog Build(IServiceProvider services, ScreenExamples examples)
    {
        var provider = services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var crawlable = new Dictionary<string, RouteCandidate>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();

        foreach (var descriptor in provider.ActionDescriptors.Items)
        {
            if (descriptor is not ControllerActionDescriptor action)
                continue;
            if (ExcludedControllers.Contains(action.ControllerName))
                continue;
            if (IsApi(action) || !IsGettable(action))
                continue;

            if (!TryBuildUrl(action, out var url, out var reason))
            {
                if (examples.For(action) is { } sample)
                    crawlable.TryAdd(sample.Url, sample);
                else
                    skipped.Add($"{action.ControllerName}/{action.ActionName} — {reason}");
                continue;
            }

            if (SweepAllowList.IsEnglishOnly(url))
                continue;

            var audience = Classify(action.EndpointMetadata);
            // These actions check the map permission inside the action, not in IAuthorizeData.
            var mapAdmin = url.StartsWith("/CityPlanning/BarrioMap/Admin", StringComparison.OrdinalIgnoreCase);
            if (mapAdmin)
                audience = Audience.Restricted;
            var actor = action.ControllerName switch
            {
                "CityPlanning" when mapAdmin => "city-planning",
                "GovernanceApplications" when action.ActionName is "Create" => "coordinator", // no existing application
                "ConsentReviewQueue" => "consent-admin",
                "Team" when audience == Audience.Restricted => "teams-admin",
                "ShiftDashboard" or "Shifts" when audience == Audience.Restricted => "shifts-admin",
                "EventsAdmin" or "EventsModeration" => "events-admin",
                "StoreAdmin" => "store-admin",
                "TicketsSalesAdmin" or "TicketsSupportAdmin" => "tickets-admin",
                "BudgetAdmin" or "Holded" or "Pleo" or "Stripe" => "finance-admin",
                "AdminLegalDocuments" or "GovernanceBoardVoting" => "board",
                "Preapprovals" => "volunteer",
                _ => audience == Audience.Public ? "volunteer" : "admin",
            };
            var candidate = new RouteCandidate(url, audience, action.ControllerName, action.ActionName, actor);
            crawlable.TryAdd(url, candidate); // first action wins when several map to the same URL
        }

        var ordered = crawlable.Values
            .OrderBy(c => c.Audience)
            .ThenBy(c => c.Url, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new SweepCatalog(ordered, skipped);
    }

    private static bool IsApi(ControllerActionDescriptor action) =>
        action.EndpointMetadata.OfType<ApiControllerAttribute>().Any();

    private static bool IsGettable(ControllerActionDescriptor action)
    {
        var methods = action.ActionConstraints?
            .OfType<HttpMethodActionConstraint>()
            .SelectMany(c => c.HttpMethods)
            .ToList();

        // No method constraint ⇒ responds to any verb (including GET).
        return methods is null
            || methods.Count == 0
            || methods.Contains("GET", StringComparer.OrdinalIgnoreCase);
    }

    private static Audience Classify(IList<object> metadata)
    {
        if (metadata.OfType<IAllowAnonymous>().Any())
            return Audience.Public;

        var authorizeData = metadata.OfType<IAuthorizeData>().ToList();
        if (authorizeData.Count == 0)
            return Audience.Public; // no auth, or only the global "must be signed in" fallback — member facing

        foreach (var data in authorizeData)
        {
            if (!string.IsNullOrEmpty(data.Roles))
                return Audience.Restricted;
            if (!string.IsNullOrEmpty(data.Policy) && !string.Equals(data.Policy, PolicyNames.AppAccess, StringComparison.Ordinal))
                return Audience.Restricted;
        }

        return Audience.Public; // gated only by AppAccess (basic active-member gate)
    }

    private static bool TryBuildUrl(ControllerActionDescriptor action, out string url, out string reason)
    {
        url = string.Empty;
        reason = string.Empty;

        var template = action.AttributeRouteInfo?.Template;
        if (!string.IsNullOrEmpty(template))
        {
            var resolved = template
                .Replace("[controller]", action.ControllerName, StringComparison.OrdinalIgnoreCase)
                .Replace("[action]", action.ActionName, StringComparison.OrdinalIgnoreCase);

            // Optional and defaulted segments can be omitted, so skip only when a required {param} is left
            // (/Legal from [HttpGet("{slug?}")] is scannable).
            var kept = new List<string>();
            foreach (var segment in resolved.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!segment.Contains('{', StringComparison.Ordinal))
                {
                    kept.Add(segment);
                    continue;
                }

                var omittable = segment.Contains("?}", StringComparison.Ordinal)
                    || segment.Contains('=', StringComparison.Ordinal);
                if (!omittable)
                {
                    reason = $"param route: {template}";
                    return false;
                }
            }

            url = "/" + string.Join('/', kept);
            return true;
        }

        // Conventional route: {controller=Home}/{action=Index}/{id?}.
        url = string.Equals(action.ActionName, "Index", StringComparison.OrdinalIgnoreCase)
            ? $"/{action.ControllerName}"
            : $"/{action.ControllerName}/{action.ActionName}";
        return true;
    }
}

internal sealed record SweepCatalog(IReadOnlyList<RouteCandidate> Crawlable, IReadOnlyList<string> SkippedParamRoutes);
