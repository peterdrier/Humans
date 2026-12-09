using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Search.Mcp;
using Humans.Search.Services;
using Humans.Search.Services.Dtos;
using NSubstitute;

namespace Humans.Search.Tests.Mcp;

public sealed class SearchToolTests
{
    private readonly ISearchService _search = Substitute.For<ISearchService>();

    [HumansFact]
    public async Task Search_HumanHit_DropsMatchContext()
    {
        var id = Guid.NewGuid();
        Returns(Bucket("Human", 0, new SearchHit(id, "Sparkle", 40, "Email", "sparkle@example.com")));

        var result = await new SearchTool(_search).SearchAsync("sparkle");

        result.Should().Equal(new SearchToolHit("Human", "Sparkle", id, 40));
    }

    [HumansFact]
    public async Task Search_ManyBuckets_OrdersAsSearchPage()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        Returns(
            Bucket("Team", 10, new SearchHit(a, "beta", 60), new SearchHit(b, "Alpha", 60)),
            Bucket("Human", 0, new SearchHit(c, "Zed", 40)));

        var result = await new SearchTool(_search).SearchAsync("al");

        result.Select(h => h.Id).Should().Equal(c, b, a);
    }

    private void Returns(params SearchBucket[] buckets) =>
        _search.SearchAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new GlobalSearchResults("q", null, buckets));

    private static SearchBucket Bucket(string key, int weight, params SearchHit[] hits) =>
        new(key, weight, key, string.Empty, typeof(object), hits);
}
