using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.CityPlanning.Services;
using Humans.Teams.Contracts;
using Microsoft.Extensions.Options;
using Humans.CityPlanning.Authorization;
using Humans.CityPlanning.Contracts;
using Humans.CityPlanning.Data;
using Microsoft.AspNetCore.Authorization;
using NodaTime;
using NodaTime.Testing;
using Microsoft.Extensions.DependencyInjection;
using Humans.Settings.Contracts;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.CityPlanning.Tests;

/// <summary>
/// An in-memory <see cref="CityPlanningDbContext"/>, a factory over the same store, and a fixed
/// clock, owned here: sharing the <c>UsersDbContext</c>-based harness would grant this project
/// <c>InternalsVisibleTo</c> on another section's context. Each test gets its own store.
/// </summary>
public abstract class CityPlanningTestBase : IDisposable
{
    private protected FakeClock Clock { get; }
    private protected CityPlanningDbContext CityPlanningDb { get; }
    private protected TestDbContextFactory<CityPlanningDbContext> CityPlanningDbFactory { get; }

    /// <summary>Who the services see as the caller; <see cref="ActAs"/> sets it.</summary>
    private protected FakeCurrentUserContext Caller { get; } = new();

    private protected ISystemRoleService Roles { get; } = Substitute.For<ISystemRoleService>();

    private readonly Dictionary<Guid, HashSet<string>> _roles = [];

    private protected CityPlanningTestBase(Instant? now = null)
    {
        var dbOptions = TestDbOptions.InMemory<CityPlanningDbContext>();

        CityPlanningDb = new CityPlanningDbContext(dbOptions);
        CityPlanningDbFactory = new TestDbContextFactory<CityPlanningDbContext>(dbOptions);
        Clock = new FakeClock(now ?? Instant.FromUtc(2026, 3, 1, 12, 0));
        Roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => Holds(call.ArgAt<Guid>(0), RoleNames.Admin));
        Roles.HasActiveRoleAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Holds(call.ArgAt<Guid>(0), call.ArgAt<string>(1)));
    }

    /// <summary>The caller becomes <paramref name="userId"/>, holding exactly <paramref name="roles"/>.</summary>
    private protected void ActAs(Guid userId, params string[] roles)
    {
        Caller.AsUser(userId);
        _roles[userId] = [.. roles];
    }

    /// <summary>The caller becomes an Admin, <paramref name="userId"/> or a fresh one.</summary>
    private protected T AsAdmin<T>(T service, Guid? userId = null)
    {
        ActAs(userId ?? Guid.NewGuid(), RoleNames.Admin);
        return service;
    }

    private bool Holds(Guid userId, string role) => _roles.TryGetValue(userId, out var held) && held.Contains(role);

    /// <summary>A caller over <see cref="Caller"/> and <see cref="Roles"/>; the team slug defaults to city-planning.</summary>
    private protected CityPlanningCaller NewCaller(ITeamService? teams = null, IOptions<CityPlanningOptions>? options = null)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        return new CityPlanningCaller(Caller, users, Roles, teams ?? Substitute.For<ITeamService>(),
            options ?? Options.Create(new CityPlanningOptions { CityPlanningTeamSlug = "city-planning" }));
    }

    /// <summary>The test event of <paramref name="year"/>: one per year, with a fixed id.</summary>
    private protected static EventSettingsInfo EventOf(int year) =>
        BurnFixtures.Burn(id: EventIdOf(year), eventName: $"Burn {year}", year: year);

    private protected static Guid EventIdOf(int year) =>
        new(0, 0, 0, [0, 0x99, 0, 0, 0, 0, (byte)(year / 100), (byte)(year % 100)]);

    /// <summary>
    /// An <see cref="ISettingsService"/> knowing one event per year from 2024 to 2028, whose active event
    /// is <paramref name="year"/>'s. Null means no active event.
    /// </summary>
    private protected static ISettingsService ActiveEvent(int? year = 2026)
    {
        var settings = Substitute.For<ISettingsService>();
        var events = Enumerable.Range(2024, 5).Select(EventOf).ToList();
        settings.GetActiveEventSettings()
            .Returns(year is { } y ? EventOf(y) : null);
        settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns(events);
        settings.GetEventSettingsByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => events.FirstOrDefault(e => e.Id == call.Arg<Guid>()));
        return settings;
    }

    /// <summary>
    /// The section's real <c>CityPlanningMapAdmin</c> policy over <see cref="NewCaller"/>,
    /// so a controller test runs the same gate production does.
    /// </summary>
    private protected IAuthorizationService MapAdminAuthorization(ITeamService? teams = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore(((ISectionPolicies)new Section()).AddPolicies);
        services.AddSingleton<IAuthorizationHandler>(new CityPlanningMapAdminHandler(NewCaller(teams)));
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    public void Dispose()
    {
        CityPlanningDb.Dispose();
        GC.SuppressFinalize(this);
    }
}
