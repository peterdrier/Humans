using Humans.Settings.Contracts;
using AwesomeAssertions;

namespace Humans.Camps.Tests;

/// <summary>
/// The /Settings#barrios tab contribution. The Policy assertion is
/// the negative case: <c>SettingsTabComposition</c> (Humans.Settings.Tests) drops any tab
/// whose policy the viewer fails, so a non-CampAdmin/Admin viewer never sees this tab.
/// </summary>
public sealed class SectionSettingsTests
{
    [HumansFact]
    public void Tabs_ReturnsTheBarriosTabGatedOnCampsManage()
    {
        var tabs = ((ISectionSettings)new Section()).Tabs().ToList();

        var tab = tabs.Single(t => string.Equals(t.Key, "barrios", StringComparison.Ordinal));
        tab.Label.Should().Be("Settings_TabBarrios");
        tab.Policy.Should().Be(CampsPolicies.Manage);
    }

    [HumansFact]
    public void Tabs_FreeCamping_RequiresIndependentPermission()
    {
        var tab = ((ISectionSettings)new Section()).Tabs()
            .Single(t => string.Equals(t.Key, "free-camping", StringComparison.Ordinal));
        tab.Label.Should().Be("Settings_TabFreeCamping");
        tab.Policy.Should().Be(Section.FreeCampingManage);
    }
}
