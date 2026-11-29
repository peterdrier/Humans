using Humans.Roles.Contracts;
using NSubstitute;

namespace Humans.Teams.Tests.Infrastructure;

/// <summary>An <see cref="IRoleService"/> serving the given roles, none by default.</summary>
internal static class TestRoles
{
    public static IRoleService With(params RoleInfo[] roles)
    {
        var service = Substitute.For<IRoleService>();
        service.GetRolesAsync(Arg.Any<CancellationToken>()).Returns(roles);
        return service;
    }
}
