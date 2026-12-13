using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Data;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using Humans.Base.Enums;
using Humans.Shifts.Data;
using Humans.Shifts.Domain;
using Humans.Shifts.Services;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NodaTime;
using Npgsql;
using NSubstitute;

namespace Humans.Shifts.Tests.Services;

/// <summary>Through the production <c>Section.Register</c>: a write on any Shifts interface shows up in the cached rows.</summary>
public class CachingShiftServiceTests
{
    [HumansFact]
    public async Task Writes_AnyInterface_RefreshCachedRotas()
    {
        var options = TestDbOptions.InMemory<ShiftsDbContext>();
        var now = Instant.FromUtc(2026, 3, 1, 12, 0);
        var rota = new Rota { Id = Guid.NewGuid(), EventSettingsId = Guid.NewGuid(), Name = "Gate", CreatedAt = now, UpdatedAt = now };
        var kept = new Shift { Id = Guid.NewGuid(), RotaId = rota.Id, Duration = Duration.FromHours(4) };
        var deleted = new Shift { Id = Guid.NewGuid(), RotaId = rota.Id, Duration = Duration.FromHours(4) };
        await using (var seed = new ShiftsDbContext(options))
        {
            seed.AddRange(rota, kept, deleted);
            await seed.SaveChangesAsync();
        }

        await using var provider = BuildProvider(options);
        var rows = provider.GetRequiredService<IShiftRotaRows>();
        (await rows.GetRotaRowsAsync()).Single().Shifts.Should().HaveCount(2);

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IShiftManagement>().DeleteShiftAsync(deleted.Id);
        (await rows.GetRotaRowsAsync()).Single().Shifts.Select(s => s.Shift.Id).Should().Equal(kept.Id);

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IShiftManagement>().DeleteRotaAsync(rota.Id, Guid.NewGuid());
        (await rows.GetRotaRowsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CopyEventRotas_ConcurrentCopies_CopyOnlyOnce()
    {
        var options = TestDbOptions.InMemory<ShiftsDbContext>();
        var now = Instant.FromUtc(2027, 5, 1, 12, 0);
        var source = Calendar("Elsewhere 2026", new LocalDate(2026, 7, 13), isActive: false);
        var target = Calendar("Elsewhere 2027", new LocalDate(2027, 7, 12), isActive: true);
        var teamId = Guid.NewGuid();
        var rota = new Rota { Id = Guid.NewGuid(), EventSettingsId = source.Id, TeamId = teamId, Name = "Bar", CreatedAt = now, UpdatedAt = now };
        await using (var seed = new ShiftsDbContext(options))
        {
            seed.EventSettings.Add(new EventSettings { Id = source.Id, CreatedAt = now, UpdatedAt = now });
            seed.Rotas.Add(rota);
            seed.Shifts.Add(new Shift { Id = Guid.NewGuid(), RotaId = rota.Id, DayOffset = 1, Duration = Duration.FromHours(4), MaxVolunteers = 2 });
            await seed.SaveChangesAsync();
        }

        var settings = Substitute.For<ISettingsService>();
        settings.GetActiveEventSettings().Returns(target.ToInfo());
        settings.GetEventSettingsByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Guid>() == source.Id ? source.ToInfo() : ci.Arg<Guid>() == target.Id ? target.ToInfo() : null);
        // Holds each caller until both have read the cached rows, so an unserialised copy races.
        var arrived = 0;
        using var bothArrived = new SemaphoreSlim(0);
        var teams = Substitute.For<ITeamService>();
        teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (Interlocked.Increment(ref arrived) == 2) bothArrived.Release(2);
            await bothArrived.WaitAsync(TimeSpan.FromSeconds(1));
            return (IReadOnlyDictionary<Guid, TeamInfo>)new Dictionary<Guid, TeamInfo>
            {
                [teamId] = new(teamId, "Bar", null, "bar", IsActive: true, IsSystemTeam: false,
                    SystemTeamType: SystemTeamType.None, RequiresApproval: false, IsPublicPage: false, IsHidden: false,
                    IsPromotedToDirectory: false, CreatedAt: now, Members: []),
            };
        });

        await using var provider = BuildProvider(options, services =>
        {
            services.AddSingleton(settings);
            services.AddSingleton(teams);
            var roles = Substitute.For<ISystemRoleService>();
            roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
            services.AddSingleton(roles);
        });
        await provider.GetRequiredService<IShiftRotaRows>().GetRotaRowsAsync();

        async Task CopyAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IShiftManagement>().CopyEventRotasAsync(source.Id);
        }
        await Task.WhenAll(Task.Run(CopyAsync), Task.Run(CopyAsync));

        await using var check = new ShiftsDbContext(options);
        (await check.Rotas.CountAsync(r => r.EventSettingsId == target.Id)).Should().Be(1);
    }

    private static TestEventCalendar Calendar(string name, LocalDate gateOpening, bool isActive) => new()
    {
        EventName = name,
        Year = gateOpening.Year,
        TimeZoneId = "Europe/Madrid",
        GateOpeningDate = gateOpening,
        BuildStartOffset = -14,
        EventEndOffset = 6,
        StrikeEndOffset = 9,
        IsActive = isActive,
    };

    private static ServiceProvider BuildProvider(
        DbContextOptions<ShiftsDbContext> options, Action<IServiceCollection>? overrides = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<IClock>());
        services.AddSingleton(Substitute.For<ISettingsService>());
        services.AddSingleton(Substitute.For<IAuditLogService>());
        services.AddSingleton(Substitute.For<IPermissionLookup>());
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        services.AddSingleton(users);
        services.AddSingleton<ICurrentUserContext>(new FakeCurrentUserContext().AsUser(Guid.NewGuid()));
        var permissions = Substitute.For<IPermissionService>();
        permissions.HasAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>()).Returns(true);
        services.AddSingleton(permissions);
        services.AddSingleton(Substitute.For<ISystemRoleService>());
        services.AddSingleton(Substitute.For<ITicketService>());
        services.AddSingleton(Substitute.For<IHostEnvironment>());
        services.AddSingleton<QueryStatistics>();
        services.AddSingleton<QueryMonitoringInterceptor>();
        services.AddSingleton(new NpgsqlDataSourceBuilder("Host=localhost").Build());
        new Section().Register(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IDbContextFactory<ShiftsDbContext>>(new TestDbContextFactory<ShiftsDbContext>(options));
        services.AddScoped(_ => new ShiftsDbContext(options));
        overrides?.Invoke(services);
        return services.BuildServiceProvider();
    }
}
