using AwesomeAssertions;
using Humans.Auth.Data;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Web.Extensions;

namespace Humans.Web.Tests.Authorization;

/// <summary>
/// The role key copy writes a list frozen in Auth, because it has to outlive <c>Permission.AdminRoles</c>. Until that
/// parameter is deleted the two must say the same thing, or the copy would leave someone without access they hold
/// today.
/// </summary>
public sealed class RoleKeyDefaultsTests
{
    private static readonly string[] HeldInCode = [RoleNames.Admin, RoleNames.Board];

    [HumansFact]
    public void Defaults_AgainstTheCodeList_AreEqual()
    {
        var inCode = Declared()
            .SelectMany(permission => permission.AdminRoles
                .Where(role => !HeldInCode.Contains(role, StringComparer.Ordinal))
                .Select(role => (role, permission.Key)));

        RoleKeyDefaultsHandover.Defaults.Should().BeEquivalentTo(inCode);
    }

    [HumansFact]
    public void Defaults_Each_IsDeclared()
    {
        var roles = SectionDiscoveryExtensions.DiscoverImplementations<ISectionRoles>()
            .SelectMany(section => section.Roles).Select(role => role.Name).ToList();
        var keys = Declared().Select(permission => permission.Key).ToList();

        RoleKeyDefaultsHandover.Defaults.Should().OnlyContain(d => roles.Contains(d.Role) && keys.Contains(d.PermissionKey));
        RoleKeyDefaultsHandover.Defaults.Should().NotContain(d => HeldInCode.Contains(d.Role));
    }

    private static List<Permission> Declared() =>
        [.. SectionDiscoveryExtensions.DiscoverImplementations<ISectionPermissions>().SelectMany(s => s.Permissions)];
}
