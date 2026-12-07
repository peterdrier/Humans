using AwesomeAssertions;
using Humans.LLMs.Services;

namespace Humans.LLMs.Tests;

public sealed class LLMModelCatalogTests
{
    private static readonly string[] Levels = ["low", "medium", "high", "xhigh", "max"];

    [HumansFact]
    public void Models_Catalog_IsWellFormed()
    {
        LLMModelCatalog.Models.Select(m => m.Id).Should().OnlyHaveUniqueItems();
        foreach (var row in LLMModelCatalog.Models)
        {
            row.Efforts.Should().OnlyContain(e => Levels.Contains(e));
            if (row.Efforts.Count == 0)
                row.DefaultEffort.Should().BeNull(row.Id);
            else
                row.Efforts.Should().Contain(row.DefaultEffort, row.Id);
            (row.Input > 0 && row.Output > 0 && row.CacheRead > 0).Should().BeTrue(row.Id);
        }
    }

    [HumansFact]
    public void FallbackModel_InCatalog_IsSelectable() =>
        LLMModelCatalog.FindSelectable(LLMsService.FallbackModel).Should().NotBeNull();

    [HumansTheory]
    [Xunit.InlineData("claude-opus-5-5", "xhigh", true)]
    [Xunit.InlineData("claude-opus-4-6", "xhigh", false)]
    [Xunit.InlineData("claude-opus-4-6", "max", true)]
    [Xunit.InlineData("claude-opus-5-5", "extreme", false)]
    [Xunit.InlineData("claude-opus-5-5", "", false)]
    [Xunit.InlineData("claude-haiku-4-5", "high", false)]
    [Xunit.InlineData("claude-opus-5-6", "high", false)]
    [Xunit.InlineData("claude-opus-5-5-20260101", "high", false)]
    public void IsValidPair_Pair_FollowsTheCatalog(string model, string effort, bool expected) =>
        LLMModelCatalog.IsValidPair(model, effort).Should().Be(expected);

    [HumansTheory]
    [Xunit.InlineData("claude-sonnet-4-6", 3, 15, "0.30")]
    [Xunit.InlineData("claude-haiku-4-5-20251001", 1, 5, "0.10")]
    [Xunit.InlineData("claude-opus-4-5-20251101", 5, 25, "0.50")]
    [Xunit.InlineData("CLAUDE-OPUS-4-6", 5, 25, "0.50")]
    [Xunit.InlineData("claude-opus-4-1-20250805", 15, 75, "1.50")]
    [Xunit.InlineData("claude-opus-4-20250514", 15, 75, "1.50")]
    [Xunit.InlineData("claude-opus-5", 5, 25, "0.50")]
    [Xunit.InlineData("claude-opus-5-5", 4, 20, "0.20")]
    [Xunit.InlineData("claude-sonnet-5", 2, 10, "0.20")]
    [Xunit.InlineData("claude-sonnet-5-5", 2, 10, "0.10")]
    [Xunit.InlineData("claude-mythos-5-1", 10, 50, "0.25")]
    [Xunit.InlineData("claude-haiku-5-5", "0.10", "0.50", "0.01")]
    [Xunit.InlineData("claude-fable-5", 10, 50, "1.00")]
    [Xunit.InlineData("claude-fable-5-1", 10, 50, "0.25")]
    [Xunit.InlineData("claude-fable-5-2", 8, 40, "0.20")]
    public void GetPrice_Model_IsThePublishedRate(string model, decimal input, decimal output, decimal cacheRead) =>
        LLMModelCatalog.GetPrice(model).Should().Be(new Humans.LLMs.Contracts.LLMModelPrice(input, output, cacheRead));

    [HumansTheory]
    [Xunit.InlineData("some-future-model")]
    [Xunit.InlineData("claude-opus-5-6")]
    [Xunit.InlineData("")]
    public void GetPrice_UnknownModel_IsPricedAsSonnet46(string model) =>
        LLMModelCatalog.GetPrice(model).Should().Be(LLMModelCatalog.GetPrice("claude-sonnet-4-6"));
}
