using AwesomeAssertions;
using Humans.Base.Models.Tables;
using Humans.Teams.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Teams.Tests;

public class TeamsBadgeRowsTests
{
    private static readonly Dictionary<Enum, string> Expected = new()
    {
        [SlotPriority.None] = "bg-light text-dark",
        [SlotPriority.Critical] = "bg-danger",
        [SlotPriority.Important] = "bg-warning text-dark",
        [SlotPriority.NiceToHave] = "bg-secondary",
    };

    [HumansFact]
    public void SectionRegistersTheExpectedBadgeClassForEveryMember()
    {
        new Section().Register(new ServiceCollection(), new ConfigurationBuilder().Build());

        foreach (var (value, cssClass) in Expected)
            EnumBadgeMap.For(value).Should().Be(cssClass, because: $"{value.GetType().Name}.{value} is registered by the section");

        foreach (var member in Enum.GetValues<SlotPriority>().Cast<Enum>())
            Expected.Should().ContainKey(member, because: $"SlotPriority.{member} needs a badge row, not the grey fallback");
    }
}
