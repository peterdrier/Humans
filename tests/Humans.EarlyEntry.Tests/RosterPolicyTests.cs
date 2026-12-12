using System.Security.Claims;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.EarlyEntry.Contracts;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Humans.EarlyEntry.Tests;

/// <summary>The roster policy through the real permission engine; only Auth's system roles and holdings are stubbed.</summary>
public sealed class RosterPolicyTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly List<Holding> _holdings = [];

    [HumansTheory]
    [InlineData(RoleNames.Admin, true)]
    [InlineData(RoleNames.Board, true)]
    [InlineData(EarlyEntryRoles.EarlyEntryAdmin, true)]
    [InlineData("ShiftsAdmin", false)]
    public async Task Roster_SystemRole_AdmitsCodeRolesOnly(string roleName, bool expected)
    {
        _roles.GetActiveForUserAsync(_userId, Arg.Any<CancellationToken>()).Returns([new SystemRoleSnapshot(roleName, null)]);

        (await AuthorizeAsync()).Should().Be(expected);
    }

    [HumansFact]
    public async Task Roster_KeyTickedOntoRole_Admits()
    {
        _roles.GetActiveForUserAsync(_userId, Arg.Any<CancellationToken>()).Returns([new SystemRoleSnapshot("ShiftsAdmin", null)]);
        _holdings.Add(new Holding(_userId, Owner: null, IsCoordinator: false, ["EarlyEntry.Roster"], "System role: ShiftsAdmin"));

        (await AuthorizeAsync()).Should().BeTrue();
    }

    private async Task<bool> AuthorizeAsync()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(_userId));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options => ((ISectionPolicies)new Section()).AddPolicies(options));
        new Humans.Permissions.Section().Register(services, new ConfigurationBuilder().Build());
        services.AddSingleton<ISectionPermissions>(new Section());
        services.AddSingleton<IPermissionSource>(new Source(_holdings));
        services.AddSingleton(_roles);
        services.AddSingleton(users);
        var caller = Substitute.For<ICurrentUserContext>();
        caller.UserId.Returns(_userId);
        caller.SystemName.Returns((string?)null);
        services.AddSingleton(caller);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test"));
        var result = await scope.ServiceProvider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(principal, EarlyEntryPolicies.Roster);
        return result.Succeeded;
    }

    private sealed class Source(IReadOnlyList<Holding> holdings) : IPermissionSource
    {
        public long Version => 0;

        public Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default) => Task.FromResult(holdings);
    }
}
