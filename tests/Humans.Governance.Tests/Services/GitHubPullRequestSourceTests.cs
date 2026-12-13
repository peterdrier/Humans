using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using Xunit;

namespace Humans.Governance.Tests.Services;

public sealed class GitHubPullRequestSourceTests
{
    private const string PullRequestUrl = "https://github.com/nobodies-collective/legal/pull/42";

    [HumansTheory]
    [InlineData(PullRequestUrl)]
    [InlineData("https://github.com/nobodies-collective/legal/pull/42/")]
    public void ParsePullRequestUrl_PullRequestUrl_ReturnsItsParts(string url) =>
        GitHubPullRequestSource.ParsePullRequestUrl(url).Should().Be(("nobodies-collective", "legal", 42));

    [HumansTheory]
    [InlineData(null)]
    [InlineData("https://github.com/nobodies-collective/legal")]
    [InlineData("https://github.com/nobodies-collective/legal/issues/42")]
    [InlineData("https://github.com/nobodies-collective/legal/pull/42/files")]
    [InlineData("http://github.com/nobodies-collective/legal/pull/42")]
    [InlineData("https://github.com.evil.example/nobodies-collective/legal/pull/42")]
    [InlineData("https://docs.google.com/document/d/abc")]
    public void ParsePullRequestUrl_OtherUrl_ReturnsNull(string? url) =>
        GitHubPullRequestSource.ParsePullRequestUrl(url).Should().BeNull();

    private static readonly string[] StatuteFiles =
        ["Estatutos/ESTATUTOS.md", "Estatutos/ESTATUTOS-EN.md", "Estatutos/ESTATUTOS-FR.md", "README.md"];

    [HumansTheory]
    [InlineData("Estatutos/ESTATUTOS-EN.md", "en", true)]
    [InlineData("Estatutos/ESTATUTOS-FR.md", "en", false)]
    [InlineData("Estatutos/ESTATUTOS.md", "en", false)]
    [InlineData("Estatutos/ESTATUTOS.md", "es", true)]
    [InlineData("Estatutos/ESTATUTOS.md", "nl", true)]
    [InlineData("README.md", "en", true)]
    public void IsInReaderLanguage_StatuteFiles_ShowsReaderTranslationOnly(string fileName, string culture, bool shown) =>
        GitHubPullRequestSource.IsInReaderLanguage(fileName, StatuteFiles, culture).Should().Be(shown);

    [HumansFact]
    public async Task FindAsync_GitHubUnreachable_ReturnsNull()
    {
        var source = new StubSource(_ => throw new HttpRequestException("down"));

        (await source.FindAsync(PullRequestUrl)).Should().BeNull();
    }

    [HumansFact]
    public async Task FindAsync_CachedRead_CallsGitHubOnce()
    {
        var source = new StubSource(_ => new GitHubPullRequestPreview("Title", "Body", []));

        await source.FindAsync(PullRequestUrl);
        var second = await source.FindAsync(PullRequestUrl);

        second!.Title.Should().Be("Title");
        source.Loads.Should().Be(1);
    }

    [HumansFact]
    public async Task FindAsync_OtherUrl_NeverCallsGitHub()
    {
        var source = new StubSource(_ => new GitHubPullRequestPreview("Title", "Body", []));

        (await source.FindAsync("https://example.org/budget.pdf")).Should().BeNull();
        source.Loads.Should().Be(0);
    }

    private sealed class StubSource(Func<int, GitHubPullRequestPreview> load) : GitHubPullRequestSource(
        Options.Create(new GitHubSettings()),
        new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0)),
        NullLogger<GitHubPullRequestSource>.Instance)
    {
        public int Loads { get; private set; }

        internal override Task<GitHubPullRequestPreview> LoadAsync(
            string owner, string repository, int number, CancellationToken ct)
        {
            Loads++;
            return Task.FromResult(load(number));
        }
    }
}
