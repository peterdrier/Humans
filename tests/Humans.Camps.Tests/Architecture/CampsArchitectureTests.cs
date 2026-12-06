using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Humans.Base.Enums;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;

namespace Humans.Camps.Tests.Architecture;

public class CampsArchitectureTests
{
    [HumansFact]
    public void CampInfo_Active_ReturnsLatestSeasonByYear()
    {
        // Smoke test: CampInfo.Active picks the highest-year season.
        var season2024 = new CampSeasonInfo(Guid.NewGuid(), Guid.NewGuid(), 2024, null,
            "Camp 2024", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
            YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null);
        var season2026 = new CampSeasonInfo(Guid.NewGuid(), Guid.NewGuid(), 2026, null,
            "Camp 2026", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
            YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null);

        var camp = new CampInfo(Guid.NewGuid(), "slug", "email@example.com", "+34 600 000 000",
            false, 0, [season2024, season2026]);

        camp.Active.Should().Be(season2026,
            because: "Active returns the season with the highest Year");
        camp.Active!.Name.Should().Be("Camp 2026");
    }

    /// <summary>
    /// <see cref="ICampManagement"/> and <see cref="ICampService"/> resolve to one singleton from the
    /// production <c>Section.Register</c>, not a test-built mirror of it.
    /// </summary>
    [HumansFact]
    public void CampInterfaces_ResolveToSameInstance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IClock>());
        new Section().Register(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var fromManagement = scope.ServiceProvider.GetRequiredService<ICampManagement>();
        var fromPublic = scope.ServiceProvider.GetRequiredService<ICampService>();

        fromManagement.Should().BeOfType<CachingCampService>(
            because: "the cache decorator is the section's public face");
        ReferenceEquals(fromManagement, fromPublic).Should().BeTrue(
            because: "both interfaces must expose the same singleton so the cache is shared");
    }
}
