using AwesomeAssertions;
using Humans.Governance.Domain;
using Humans.Governance.Services.Contributors;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Tests.Infrastructure;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Governance.Tests.Services;

public sealed class GeneralAssemblyCalendarContributorTests : IDisposable
{
    private const string MeetingUrl = "https://meet.example.org/ga";

    private readonly AssemblyVoteServiceFixture _fx = new();
    private readonly Guid _actorId = Guid.NewGuid();

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [HumansFact]
    public async Task GetCalendarItemsForUserAsync_Announced_ListsMeetingLink()
    {
        var contributor = NewContributor();
        var assemblyId = await CreateAssemblyAsync();

        (await contributor.GetCalendarItemsForUserAsync(Guid.NewGuid(), Ct)).Should().BeEmpty();

        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId, Ct);
        var item = (await contributor.GetCalendarItemsForUserAsync(Guid.NewGuid(), Ct)).Should().ContainSingle().Subject;

        item.Uid.Should().Be($"general-assembly-{assemblyId}@humans.nobodies.team");
        item.Summary.Should().Be("General Assembly");
        item.LocationUrl.Should().Be(MeetingUrl);
        item.Location.Should().BeNull();
        item.Url.Should().Be($"/Governance/Assembly/{assemblyId}");
    }

    private GeneralAssemblyCalendarContributor NewContributor()
    {
        var localizer = Substitute.For<IStringLocalizer<GovernanceResource>>();
        localizer["Governance_Assembly_Title"].Returns(new LocalizedString("Governance_Assembly_Title", "General Assembly"));
        return new GeneralAssemblyCalendarContributor(_fx.Service, localizer);
    }

    private async Task<Guid> CreateAssemblyAsync() =>
        (await _fx.Service.CreateAssemblyAsync(
            new GeneralAssemblyDraft(
                _fx.Clock.GetCurrentInstant() + Duration.FromDays(15),
                MeetingUrl,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Join at 18:00." }),
            _actorId, Ct))!.Value;
}
