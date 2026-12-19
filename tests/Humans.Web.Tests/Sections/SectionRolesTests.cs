using System.Globalization;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Base;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Web.Authorization;
using Humans.Web.Extensions;
using Humans.Web.Tests.Architecture.Ratchet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Humans.Web.Tests.Sections;

/// <summary>
/// The cross-section role invariants over the real discovered <see cref="ISectionRoles"/> contributions: naming,
/// the admin-shell gate derived from them, and that no name rows are stored under has been lost.
/// </summary>
public class SectionRolesTests
{
    private static readonly IReadOnlyList<ISectionRoles> Contributors =
        SectionDiscoveryExtensions.DiscoverImplementations<ISectionRoles>();

    private static readonly RoleCatalog Catalog = new(Contributors);

    /// <summary>
    /// Every name auth_role_assignments rows are stored under on QA and production. A name leaves this list only in
    /// the PR that registers the handover rewriting its rows.
    /// </summary>
    private static readonly string[] ShippedStoredNames =
    [
        "Admin", "Board",
        "UsersAdmin",
        "TeamsAdmin",
        "CampsAdmin",
        "TicketsAdmin",
        "ConsentAdmin",
        "EventsAdmin",
        "FinanceAdmin",
        "StoreAdmin",
        "CantinaAdmin",
        "RideshareAdmin",
        "EarlyEntryAdmin",
        "ShiftsAdmin",
        "ShiftsNoInfo", "NoInfoAdmin",
        "GrantsAdmin",
        "SurveysAdmin",
        "RolesAdmin",
        "TasksAdmin",
    ];

    /// <summary>
    /// Stored names whose role was removed on purpose, not renamed: their rows stay as history and grant nothing.
    /// Shifts NoInfo was retired by Peter on 2026-11-26 with no replacement yet.
    /// </summary>
    private static readonly string[] RetiredStoredNames = ["ShiftsNoInfo", "NoInfoAdmin"];

    [HumansFact]
    public void StoredRoleNames_Each_ResolvesToRole()
    {
        var lost = ShippedStoredNames.Except(RetiredStoredNames, StringComparer.Ordinal)
            .Where(n => !Catalog.Contains(n)).ToList();

        lost.Should().BeEmpty(
            because: "a stored role name that no longer resolves silently strips the role from everyone holding it; "
                   + "rename with a handover that rewrites the rows");
    }

    /// <summary>Retired handovers rerun at every start-up, so a role declared under a frozen name loses its holders on every boot.</summary>
    [HumansFact]
    public void DeclaredRoles_FrozenHandoverName_IsRefused()
    {
        var frozen = RoleRenamesHandover.Renames.Select(r => (Name: r.Former, Handover: RoleRenamesHandover.Key))
            .Concat(RetiredRolesHandover.Names.Select(n => (Name: n, Handover: RetiredRolesHandover.Key)))
            .ToList();

        var reused = Catalog.Roles
            .SelectMany(role => frozen.Where(f => string.Equals(f.Name, role.Name, StringComparison.Ordinal))
                .Select(f => $"{role.Name} (frozen by {f.Handover})"))
            .ToList();

        reused.Should().BeEmpty(because: "a name an Auth handover rewrites or ends is never declared as a role again");
    }

    [HumansFact]
    public void CurrentRoles_Each_IsStoredName()
    {
        var unlisted = Catalog.Roles.Select(r => r.Name).Except(ShippedStoredNames, StringComparer.Ordinal).ToList();

        unlisted.Should().BeEmpty(because: "a new role's name joins ShippedStoredNames in the PR that ships it");
    }

    [HumansFact]
    public void SectionRoles_Each_CarriesSectionName()
    {
        // Admin and Board are the two system-wide roles; Auth declares them without a prefix.
        var offenders = Contributors
            .SelectMany(c => c.Roles.Select(r => (Section: SectionDiscoveryExtensions.SectionName(c.GetType().Assembly), r.Name)))
            .Where(x => x.Name is not (RoleNames.Admin or RoleNames.Board))
            .Where(x => !x.Name.StartsWith(x.Section, StringComparison.Ordinal))
            .ToList();

        offenders.Should().BeEmpty(because: "a role is named <Section><Role> so its owner is readable from the name");
    }

    [HumansFact]
    public void AdminBoardRoles_Declared_OnceByAuth()
    {
        var system = Contributors
            .SelectMany(c => c.Roles.Select(r => (Section: SectionDiscoveryExtensions.SectionName(c.GetType().Assembly), r.Name)))
            .Where(x => x.Name is RoleNames.Admin or RoleNames.Board)
            .ToList();

        system.Should().BeEquivalentTo([("Auth", RoleNames.Admin), ("Auth", RoleNames.Board)]);
    }

    [HumansFact]
    public void AnyAdminRole_Admits_AdminShellRoles()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        foreach (var contributor in Contributors)
            services.AddSingleton(contributor);
        services.AddSingleton(sp => new RoleCatalog(sp.GetServices<ISectionRoles>()));
        services.AddHumansAuthorizationPolicies();
        using var provider = services.BuildServiceProvider();

        var policy = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.GetPolicy(PolicyNames.AnyAdminRole);
        var allowed = policy!.Requirements.Should().ContainSingle().Which
            .Should().BeOfType<RolesAuthorizationRequirement>().Which.AllowedRoles.ToList();

        allowed.Should().BeEquivalentTo(Catalog.Roles.Where(r => r.OpensAdminShell).Select(r => r.Name));
        allowed.Should().Contain([RoleNames.Admin, RoleNames.Board]);
    }

    /// <summary>The Staff page shows each role's blurb from SharedResource, keyed by role name.</summary>
    [HumansFact]
    public void RoleBlurbs_EveryRole_HasMatchingResource()
    {
        var localizer = new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance).Create(typeof(SharedResource));
        var english = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            foreach (var role in Catalog.Roles)
                localizer["About_Staff_Blurb_" + role.Name].Value.Should().Be(role.Blurb);
        }
        finally
        {
            CultureInfo.CurrentUICulture = english;
        }
    }

    private static readonly Regex Heading = new(@"^##\s+As\s+an?\s.*?\((?<paren>[^()]*)\)\s*$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The Guide scopes a section by the titles in its heading parentheticals; the Guide's own tests check them
    /// against a fixture catalog, this one against the roles the sections really declare.
    /// </summary>
    [HumansFact]
    public void GuideHeadings_Parentheticals_NameCataloguedTitles()
    {
        var unknown = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(RatchetTestRunner.LocateRepoRoot(), "docs", "guide"), "*.md"))
        {
            foreach (var line in File.ReadLines(file))
            {
                var match = Heading.Match(line.TrimEnd('\r'));
                if (!match.Success)
                    continue;

                // "## As a [Coordinator](Glossary.md#coordinator)": a link destination, not a role scope.
                var open = match.Groups["paren"].Index - 1;
                if (open >= 1 && line[open - 1] == ']')
                    continue;

                foreach (var token in match.Groups["paren"].Value
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!string.Equals(token, "Camp Lead", StringComparison.OrdinalIgnoreCase)
                        && Catalog.FindByTitle(token) is null)
                    {
                        unknown.Add($"{Path.GetFileName(file)}: ({token})");
                    }
                }
            }
        }

        unknown.Should().BeEmpty(because: "a parenthetical that names no role title reaches nobody");
    }
}
