using Humans.Events.Services.Dtos;
using AwesomeAssertions;
using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Events.ViewComponents;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Configuration;
using NodaTime;
using NSubstitute;

namespace Humans.Events.Tests.ViewComponents;

/// <summary>
/// The /Settings#event-guide tab builds the guide-settings form model.
/// </summary>
public sealed class EventGuideSettingsTabViewComponentTests
{
    private readonly IEventManagement _guide = Substitute.For<IEventManagement>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();

    private EventGuideSettingsTabViewComponent BuildSut(bool enabled)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Features:Events"] = enabled ? "true" : "false",
            })
            .Build();
        return new EventGuideSettingsTabViewComponent(_guide, _settings, config);
    }

    [HumansFact]
    public async Task InvokeAsync_GuideDisabled_ShowsFlagInsteadOfUnsavableForm()
    {
        var result = await BuildSut(enabled: false).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().Be("Features:Events = false");
        await _guide.DidNotReceive().GetGuideSettingsAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task InvokeAsync_NoGuideSettings_ReturnsEmptyForm()
    {
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>()).Returns((EventGuideSettingsView?)null);

        var sut = BuildSut(enabled: true);
        var result = await sut.InvokeAsync();
        var model = (GuideSettingsViewModel)((ViewViewComponentResult)result).ViewData!.Model!;

        model.Id.Should().BeNull();
        model.MaxPrintSlots.Should().Be(100);
        model.AvailableEventSettings.Should().BeEmpty();
    }

    [HumansFact]
    public async Task InvokeAsync_ExistingGuideSettings_MapsIds()
    {
        var settingsId = Guid.NewGuid();
        var existingId = Guid.NewGuid();
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>()).Returns(new EventGuideSettingsView(
            Id: existingId,
            EventSettingsId: settingsId,
            SubmissionOpenAt: Instant.FromUtc(2026, 1, 1, 0, 0),
            SubmissionCloseAt: Instant.FromUtc(2026, 6, 1, 0, 0),
            GuidePublishAt: Instant.FromUtc(2026, 6, 15, 0, 0),
            MaxPrintSlots: 50,
            TimeZoneId: "Europe/Madrid"));
        var edition = new EventSettingsInfo(
            Id: settingsId, EventName: "Test Burn", Year: 2026, TimeZoneId: "Europe/Madrid",
            GateOpeningDate: new LocalDate(2026, 7, 9), BuildStartOffset: -25, EventEndOffset: 6,
            StrikeEndOffset: 9,
            EarlyEntryCapacity: new Dictionary<int, int>(), BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null, Status: EventSettingsStatus.Active);
        _settings.GetEventSettingsByIdAsync(settingsId, Arg.Any<CancellationToken>()).Returns(edition);
        var active = edition with { Id = Guid.NewGuid() };
        _settings.GetActiveEventSettings().Returns(active);

        var sut = BuildSut(enabled: true);
        var result = await sut.InvokeAsync();
        var model = (GuideSettingsViewModel)((ViewViewComponentResult)result).ViewData!.Model!;

        model.Id.Should().Be(existingId);
        model.EventSettingsId.Should().Be(settingsId);
        model.MaxPrintSlots.Should().Be(50);
        model.TimeZoneId.Should().Be("Europe/Madrid");
        model.AvailableEventSettings.Should().ContainSingle().Which.Id.Should().Be(active.Id);
    }
}
