using AwesomeAssertions;
using Humans.Base;
using Humans.Base.Interfaces;
using Humans.Development.Controllers;
using Humans.Development.Models;
using Humans.Shifts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Humans.Development.Tests;

/// <summary>
/// The page is only an audit if it reads every set the catalog knows: Shared first, then each
/// section with a resource marker, by name, and a grand total that is the honest sum.
/// </summary>
public class TranslationsPageModelBuilderTests
{
    private static readonly IStringLocalizerFactory Factory = new ResourceManagerStringLocalizerFactory(
        Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);

    private static readonly SectionInfo[] SampleSections =
    [
        new("Development", IsActive: true) { ResourceType = typeof(DevelopmentResource) },
        new("Shifts", IsActive: true) { ResourceType = typeof(ShiftsResource) },
    ];

    private static TranslationsPageViewModel Build(params SectionInfo[] sections) => Build(sections, null, null);

    private static TranslationsPageViewModel Build(SectionInfo[] sections, string? set, string? query)
    {
        var catalog = Substitute.For<ISectionCatalog>();
        catalog.Sections.Returns(sections);
        return TranslationsPageModelBuilder.Build(Factory.Create(typeof(SharedResource)), Factory, catalog, set, query);
    }

    [HumansFact]
    public void Translations_WithSectionResources_RendersGalleryPerSet()
    {
        var catalog = Substitute.For<ISectionCatalog>();
        catalog.Sections.Returns(
        [
            new SectionInfo("Shifts", IsActive: true) { ResourceType = typeof(ShiftsResource) },
            new SectionInfo("Debug", IsActive: true),
        ]);

        var model = new DevelopmentController().Translations(catalog, new StringLocalizer<SharedResource>(Factory), Factory)
            .Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<TranslationsPageViewModel>().Subject;

        model.Sets.Select(s => s.Name).Should().Equal(TranslationsPageModelBuilder.SharedName, "Shifts");
    }

    [HumansFact]
    public void Build_Sets_ListSharedFirst()
    {
        var model = Build(
            new SectionInfo("Shifts", IsActive: true) { ResourceType = typeof(ShiftsResource) },
            new SectionInfo("Debug", IsActive: true),
            new SectionInfo("Development", IsActive: true) { ResourceType = typeof(DevelopmentResource) });

        model.Sets.Select(s => s.Name).Should().Equal(TranslationsPageModelBuilder.SharedName, "Development", "Shifts");
        model.Sets.Should().OnlyContain(s => s.Gallery.TotalKeys > 0,
            because: "a set resolving zero keys means its resx was never found");
    }

    [HumansFact]
    public void TotalKeys_IsSumOfEverySet()
    {
        var model = Build(
            new SectionInfo("Development", IsActive: true) { ResourceType = typeof(DevelopmentResource) },
            new SectionInfo("Shifts", IsActive: true) { ResourceType = typeof(ShiftsResource) });

        model.TotalKeys.Should().Be(model.Sets.Sum(s => s.Gallery.TotalKeys));
        model.TotalKeys.Should().BeGreaterThan(model.Sets[0].Gallery.TotalKeys);
    }

    [HumansFact]
    public void Build_UnknownSet_UsesShared()
    {
        var development = Build(SampleSections, "development", null);
        development.SelectedSet.Should().Be("Development");
        development.Rows.Should().HaveCount(development.Selected!.Gallery.TotalKeys).And.OnlyContain(h => string.Equals(h.Set, "Development", StringComparison.Ordinal));

        Build(SampleSections, "NoSuchSet", null).SelectedSet.Should().Be(TranslationsPageModelBuilder.SharedName);
    }

    [HumansFact]
    public void Build_SearchWithChosenSet_SearchesThatSet()
    {
        var shiftsKey = Build(SampleSections).Sets.Single(s => string.Equals(s.Name, "Shifts", StringComparison.Ordinal)).Gallery.Groups[0].Rows[0].Key;

        Build(SampleSections, "Development", shiftsKey.ToLowerInvariant()).Rows
            .Should().OnlyContain(h => string.Equals(h.Set, "Development", StringComparison.Ordinal));
        Build(SampleSections, TranslationsPageModelBuilder.AllName, shiftsKey.ToLowerInvariant()).Rows
            .Should().Contain(h => string.Equals(h.Set, "Shifts", StringComparison.Ordinal) && string.Equals(h.Row.Key, shiftsKey, StringComparison.Ordinal));
        Build(SampleSections, TranslationsPageModelBuilder.AllName, null).Rows
            .Should().BeEmpty(because: "every set without a search would render all keys at once");
    }
}
