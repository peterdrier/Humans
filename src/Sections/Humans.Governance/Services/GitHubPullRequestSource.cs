using System.Globalization;
using System.Text.RegularExpressions;
using Humans.Base.Caching;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Governance.Services.Dtos;
using Microsoft.Extensions.Options;
using NodaTime;
using Octokit;

namespace Humans.Governance.Services;

/// <summary>
/// The pull request an agenda item links to, so members read the proposed change without leaving Humans. The one
/// place in the section that names an Octokit type. Uses the <see cref="GitHubSettings"/> token the legal-repo reads
/// use, because that repo is private. A cache hit never calls GitHub; a failure is cached briefly and reads as null.
/// </summary>
internal partial class GitHubPullRequestSource : TrackedCache<string, GitHubPullRequestSource.Fetch>
{
    private static readonly Duration Fresh = Duration.FromMinutes(10);
    private static readonly Duration AfterFailure = Duration.FromMinutes(1);

    // Bound the wait before the agenda page falls back to the plain link.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    // One page of the files API; the PR link carries the rest.
    private const int MaxFiles = 100;

    [GeneratedRegex(
        @"^https://github\.com/(?<owner>[A-Za-z0-9-]+)/(?<repo>[A-Za-z0-9._-]+)/pull/(?<number>[1-9][0-9]{0,8})/?$",
        RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase,
        1000)]
    private static partial Regex PullRequestUrl();

    // The legal repo's convention: "name.md" is the Spanish original, "name-en.md" its English translation.
    [GeneratedRegex(@"^(?<name>.+?)-(?<lang>[A-Za-z]{2})\.md$", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex TranslationFile();

    private readonly GitHubClient _client;
    private readonly IClock _clock;
    private readonly ILogger<GitHubPullRequestSource> _logger;

    public GitHubPullRequestSource(
        IOptions<GitHubSettings> settings, IClock clock, ILogger<GitHubPullRequestSource> logger)
        : base("Governance.GitHubPullRequests", warmOnStartup: false, logger)
    {
        _clock = clock;
        _logger = logger;
        _client = new GitHubClient(new ProductHeaderValue("NobodiesHumansGovernance"));
        _client.SetRequestTimeout(RequestTimeout);
        if (!string.IsNullOrEmpty(settings.Value.AccessToken))
            _client.Credentials = new Credentials(settings.Value.AccessToken);
    }

    /// <summary>A cached read with the instant it goes stale; <see cref="Preview"/> is null after a failure.</summary>
    internal sealed record Fetch(GitHubPullRequestPreview? Preview, Instant StaleAt);

    /// <summary>Null when <paramref name="url"/> is not <c>https://github.com/{owner}/{repo}/pull/{number}</c>.</summary>
    internal static (string Owner, string Repository, int Number)? ParsePullRequestUrl(string? url)
    {
        var match = PullRequestUrl().Match(url?.Trim() ?? string.Empty);
        return match.Success
            ? (match.Groups["owner"].Value, match.Groups["repo"].Value,
                int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>
    /// Whether a reader in <paramref name="culture"/> sees <paramref name="fileName"/>'s diff: a translation only in
    /// their language, an original only when <paramref name="fileNames"/> holds no translation of it into their language.
    /// Every language's copy of one change would fill the page with other languages, and browsers then offer to translate it.
    /// </summary>
    internal static bool IsInReaderLanguage(string fileName, IReadOnlyCollection<string> fileNames, string culture)
    {
        if (TranslationOf(fileName) is { } translation)
            return string.Equals(translation.Language, culture, StringComparison.Ordinal);

        return !fileNames.Any(other => TranslationOf(other) is { } t
                                       && string.Equals(t.Language, culture, StringComparison.Ordinal)
                                       && string.Equals(t.Original, fileName, StringComparison.Ordinal));
    }

    private static (string Original, string Language)? TranslationOf(string fileName)
    {
        var match = TranslationFile().Match(fileName);
        if (!match.Success) return null;

        var language = match.Groups["lang"].Value.ToLowerInvariant();
        return language.IsSupportedCultureCode() ? (match.Groups["name"].Value + ".md", language) : null;
    }

    /// <summary>
    /// The pull request behind <paramref name="url"/>; null for any other link, or when GitHub cannot be read.
    /// </summary>
    public async Task<GitHubPullRequestPreview?> FindAsync(string? url, CancellationToken ct = default)
    {
        if (ParsePullRequestUrl(url) is not { } pr) return null;
        var (owner, repository, number) = pr;

        var key = $"{owner}/{repository}#{number}".ToLowerInvariant();
        var now = _clock.GetCurrentInstant();
        if (TryGet(key, out var cached) && cached.StaleAt > now) return cached.Preview;

        GitHubPullRequestPreview? preview = null;
        try
        {
            preview = await LoadAsync(owner, repository, number, ct);
        }
        catch (ApiException ex) when (!ct.IsCancellationRequested)
        {
            // Status code only: the message can carry GitHub's HTML error body.
            _logger.LogWarning("GitHub refused pull request {Key}: {StatusCode}; the agenda shows the plain link",
                key, ex.StatusCode);
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("GitHub could not be reached for pull request {Key}: {Error}; the agenda shows the plain link",
                key, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("GitHub timed out reading pull request {Key}; the agenda shows the plain link", key);
        }

        Set(key, new Fetch(preview, now + (preview is null ? AfterFailure : Fresh)));
        return preview;
    }

    /// <summary>Reads the pull request from GitHub. Overridden in tests.</summary>
    internal virtual async Task<GitHubPullRequestPreview> LoadAsync(
        string owner, string repository, int number, CancellationToken ct)
    {
        var pullRequest = await _client.PullRequest.Get(owner, repository, number).WaitAsync(ct);
        var files = await _client.PullRequest.Files(owner, repository, number,
            new ApiOptions { StartPage = 1, PageCount = 1, PageSize = MaxFiles }).WaitAsync(ct);

        return new GitHubPullRequestPreview(
            pullRequest.Title,
            pullRequest.Body ?? string.Empty,
            [.. files.Select(f => new GitHubPullRequestFile(f.FileName, f.Patch))]);
    }
}
