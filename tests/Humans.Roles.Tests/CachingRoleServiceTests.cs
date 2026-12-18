using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Roles.Contracts;
using Humans.Roles.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Roles.Tests;

public sealed class CachingRoleServiceTests
{
    [HumansFact]
    public async Task AssignAsync_InnerThrows_ClearsCache()
    {
        var owner = new Owner("Team", Guid.NewGuid());
        RoleInfo Role(string name) => new(Guid.NewGuid(), owner, name, name.ToLowerInvariant(), null, null, 1, [], 0,
            RolePeriod.Event, null, true, false, [], []);
        var injected = new InvalidOperationException("audit failed after commit");
        var inner = Substitute.For<IRoleManagementService>();
        inner.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([Role("Lead")], [Role("Lead"), Role("Planner")]);
        inner.AssignAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(injected);
        var services = new ServiceCollection();
        services.AddKeyedScoped(CachingRoleService.InnerServiceKey, (_, _) => inner);
        await using var provider = services.BuildServiceProvider();
        var cache = new CachingRoleService(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<CachingRoleService>.Instance);
        (await cache.GetRolesAsync()).Should().ContainSingle();

        var assign = () => cache.AssignAsync(Guid.NewGuid(), Guid.NewGuid());

        (await assign.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(injected);
        (await cache.GetRolesAsync()).Should().HaveCount(2);
    }
}
