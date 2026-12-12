using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Demo;
using Humans.Development.Data;
using Humans.Development.Domain;
using Humans.Development.Jobs;
using Humans.Development.Services.Demo;
using Humans.Integration.Tests.Infrastructure;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Development;

public class DemoWorldTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    // Small enough that reset's purges, about a second and a half each, fit CI's five-minute quiet limit.
    private const int CastSize = 30;

    private WebApplicationFactory<Program> _demoHost = null!;

    [HumansFact(Timeout = 300000)]
    public async Task Build_Twice_AddsNothingSecondTime()
    {
        var adminId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        var eventId = await Factory.SeedActiveEventAsync();
        using (var scope = Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IShiftSeeding>().SetShiftBrowsingOpenAsync(eventId, isOpen: true);

        // Started after the seeding, so its caches load the open event.
        await using var demoHost = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<DemoCastOptions>(o => o.Size = CastSize)));
        _demoHost = demoHost;

        var first = await RunAsync(reset: false, adminId);
        first.Should().NotContain(line => line.Contains("failed", StringComparison.OrdinalIgnoreCase));
        var crowd = await MadeCrowdAsync(generation: 1);
        crowd.Should().HaveCount(CastSize);
        var users = await UserInfosAsync(crowd);
        users.Should().AllSatisfy(u => u.Should().NotBeNull());
        using (var scope = _demoHost.Services.CreateScope())
        {
            var roster = await scope.ServiceProvider.GetRequiredService<ITeamService>().GetTeamAsync(SystemTeamIds.Volunteers);
            var members = roster!.Members.Select(member => member.UserId).ToHashSet();
            users.Should().Contain(u => u != null && !u.IsFake && u.State == UserState.Active
                && members.Contains(u.Id), "Community needs a non-test Volunteer even without required documents");
        }
        (await LedgerAsync()).Where(e => e.Key.StartsWith(RotaKeyPrefix, StringComparison.Ordinal))
            .Should().NotBeEmpty().And.AllSatisfy(e => e.State.Should().Be(DemoLedgerState.Made));

        var made = (await LedgerAsync()).Count;
        await RunAsync(reset: false, adminId);
        (await LedgerAsync()).Should().HaveCount(made, "a second build adds nothing");

        var reset = await RunAsync(reset: true, adminId);
        reset.Should().Contain("Generation 1 retired.");
        (await UserInfosAsync(crowd)).Should().AllSatisfy(u => u.Should().BeNull(), "a retired cast member is erased");
        (await MadeCrowdAsync(generation: 2)).Should().HaveCount(CastSize)
            .And.NotIntersectWith(crowd);
        (await LedgerAsync()).Where(e => e.Generation == 1 && e.Key.StartsWith(TeamsDemo.TeamKeyPrefix, StringComparison.Ordinal))
            .Should().NotBeEmpty().And.AllSatisfy(e => e.State.Should().Be(DemoLedgerState.Retired));
        (await LedgerAsync()).Where(e => e.Generation == 1 && e.Key.StartsWith(RotaKeyPrefix, StringComparison.Ordinal))
            .Should().AllSatisfy(e => e.State.Should().Be(DemoLedgerState.Retired));
    }

    private const string RotaKeyPrefix = "shifts:rota:";

    private async Task<IReadOnlyList<string>> RunAsync(bool reset, Guid actorId)
    {
        using var scope = _demoHost.Services.CreateScope();
        // The real off-request job enters this scope in CronRunner before running the stories.
        using var caller = scope.ServiceProvider.GetRequiredService<ISystemCallerScope>().Enter(nameof(DemoWorldJob));
        return await scope.ServiceProvider.GetRequiredService<DemoWorldRunner>().RunAsync(reset, actorId, CancellationToken.None);
    }

    private async Task<IReadOnlyList<DemoLedgerEntry>> LedgerAsync() =>
        await _demoHost.Services.GetRequiredService<IDemoLedgerRepository>().GetAllAsync(CancellationToken.None);

    private async Task<List<Guid>> MadeCrowdAsync(int generation) =>
        [.. (await LedgerAsync())
            .Where(e => e.Generation == generation && e.State == DemoLedgerState.Made
                && e.Key.StartsWith(DemoCast.HumanKeyPrefix, StringComparison.Ordinal))
            .Select(e => e.EntityId)];

    private async Task<List<UserInfo?>> UserInfosAsync(IEnumerable<Guid> ids)
    {
        using var scope = _demoHost.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var infos = new List<UserInfo?>();
        foreach (var id in ids)
            infos.Add(await users.GetUserInfoAsync(id));
        return infos;
    }
}
