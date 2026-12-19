using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Web.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Web.Tests.Authorization;

/// <summary>
/// Every declared permission key against every system role, through the real permission engine and the sections' own
/// declarations: the table is who holds a key everywhere with no holding on an owner. A new key, or a role gaining or
/// losing one, has to change this table.
/// </summary>
public sealed class PermissionKeyHoldersTests
{
    private const string Team = "Team";
    private const string Workgroup = "Workgroup";

    /// <summary>Besides Admin, who holds everything. Includes what the verb ladder adds (Manage includes View).</summary>
    private static readonly Dictionary<string, string[]> Holders = new(StringComparer.Ordinal)
    {
        ["Budget.Manage"] = ["FinanceAdmin"],
        ["EarlyEntry.Manage"] = ["TeamsAdmin", "EarlyEntryAdmin"],
        ["EarlyEntry.View"] = [RoleNames.Board, "EarlyEntryAdmin", "TeamsAdmin"],
        ["Expenses.Manage"] = ["FinanceAdmin"],
        ["FreeCamping.Manage"] = [],
        ["Google.Manage"] = ["TeamsAdmin"],
        ["Shifts.Manage"] = ["ShiftsAdmin"],
        ["Store.Manage"] = ["StoreAdmin", "TeamsAdmin"],
        ["Surveys.Manage"] = ["SurveysAdmin"],
        ["Surveys.View"] = ["SurveysAdmin"],
        ["Tasks.Manage"] = ["TasksAdmin"],
        ["Teams.Manage"] = ["TeamsAdmin"],
    };

    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();

    [HumansFact]
    public void DeclaredKeys_Each_IsInTheTable() =>
        Declared().Select(p => p.Key).Should().BeEquivalentTo(Holders.Keys);

    [HumansFact]
    public async Task SystemRole_HoldsOnlyItsListedKeys()
    {
        var roleNames = SectionDiscoveryExtensions.DiscoverImplementations<ISectionRoles>()
            .SelectMany(section => section.Roles)
            .Select(role => role.Name)
            .Union([RoleNames.Admin, RoleNames.Board], StringComparer.Ordinal)
            .ToList();
        roleNames.Should().Contain(Holders.Values.SelectMany(roles => roles));

        using var scope = new AssertionScope();
        foreach (var roleName in roleNames)
        {
            await using var provider = Build(roleName);
            await using var services = provider.CreateAsyncScope();
            var permissions = services.ServiceProvider.GetRequiredService<IPermissionService>();

            foreach (var permission in Declared())
            {
                var held = permission.OwnerKinds.Count == 0
                    ? await permissions.HasAsync(permission.Key)
                    : await permissions.HasAsync(permission.Key, new Owner(permission.OwnerKinds[0], OwnerId));

                held.Should().Be(
                    string.Equals(roleName, RoleNames.Admin, StringComparison.Ordinal)
                    || Holders[permission.Key].Contains(roleName, StringComparer.Ordinal),
                    $"{roleName} and {permission.Key}");
            }
        }
    }

    private static List<Permission> Declared() =>
        [.. SectionDiscoveryExtensions.DiscoverImplementations<ISectionPermissions>().SelectMany(s => s.Permissions)];

    private static ServiceProvider Build(string roleName)
    {
        var roles = Substitute.For<ISystemRoleService>();
        roles.GetActiveForUserAsync(UserId, Arg.Any<CancellationToken>()).Returns([new SystemRoleSnapshot(roleName, null)]);
        var caller = Substitute.For<ICurrentUserContext>();
        caller.UserId.Returns(UserId);
        caller.SystemName.Returns((string?)null);

        var services = new ServiceCollection();
        services.AddLogging();
        new Humans.Permissions.Section().Register(services, new ConfigurationBuilder().Build());
        foreach (var section in SectionDiscoveryExtensions.DiscoverImplementations<ISectionPermissions>())
            services.AddSingleton(section);
        services.AddSingleton<IOwnerKind>(new Owners(Team));
        services.AddSingleton<IOwnerKind>(new Owners(Workgroup));
        services.AddSingleton(roles);
        services.AddSingleton(caller);
        return services.BuildServiceProvider();
    }

    private sealed class Owners(string kind) : IOwnerKind
    {
        public string Kind => kind;

        public long Version => 0;

        public Task<IReadOnlyList<OwnerNode>> GetOwnersAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OwnerNode>>([new OwnerNode(OwnerId, ParentId: null, IsActive: true, IsSystem: false)]);
    }
}
