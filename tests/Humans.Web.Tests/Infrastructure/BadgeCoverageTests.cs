using AwesomeAssertions;
using Humans.Base.Models.Tables;
using Xunit;

namespace Humans.Web.Tests.Infrastructure;

/// <summary>Once the app has composed every section, each enum a section gives badges to has a badge for every value.</summary>
public sealed class BadgeCoverageTests(NoDatabaseFactory factory) : IClassFixture<NoDatabaseFactory>
{
    [HumansFact]
    public void Sections_MappedEnums_CoverEveryValue()
    {
        _ = factory.Services;

        EnumBadgeMap.Unmapped().Select(v => $"{v.GetType().Name}.{v}").Should().BeEmpty();
    }
}
