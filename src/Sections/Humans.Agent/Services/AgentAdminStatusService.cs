using Humans.Agent.Contracts;
using Humans.Agent.Data;
using Humans.Agent.Services.Stores;
using NodaTime;
using Humans.Agent.Models;
using Humans.Agent.Services.Anthropic;
using Microsoft.Extensions.Options;

namespace Humans.Agent.Services;

internal sealed class AgentAdminStatusService(
    IAgentRepository repo,
    IAgentSettingsService settings,
    IAgentRateLimitStore rateLimit,
    IAgentRetentionRunStore retention,
    IOptions<AnthropicOptions> anthropicOptions,
    IClock clock) : IAgentAdminStatusService
{
    public async Task<AgentAdminStatusReport> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetCurrentInstant();
        var window24Hours = now - Duration.FromDays(1);
        var window7Days = now - Duration.FromDays(7);
        var window30Days = now - Duration.FromDays(30);

        // MTD in UTC (matches the rest of admin diagnostics).
        var utcNow = now.InUtc();
        var firstOfMonth = new LocalDate(utcNow.Year, utcNow.Month, 1)
            .AtStartOfDayInZone(DateTimeZone.Utc).ToInstant();

        var startOfWindow = firstOfMonth < window30Days ? firstOfMonth : window30Days;

        var rows = await repo.ListMessagesSinceAsync(startOfWindow, cancellationToken);

        var settings1 = settings.Current;
        var defaultModel = settings1.Model;

        // Conversation counts from the parent table — handles convs with no new messages in window.
        var convCount24Hours = await repo.CountConversationsInWindowAsync(window24Hours, now, cancellationToken);
        var convCount7Days = await repo.CountConversationsInWindowAsync(window7Days, now, cancellationToken);
        var convCount30Days = await repo.CountConversationsInWindowAsync(window30Days, now, cancellationToken);

        var usage24Hours = BuildUsage(rows, window24Hours, convCount24Hours);
        var usage7Days = BuildUsage(rows, window7Days, convCount7Days);
        var usage30Days = BuildUsage(rows, window30Days, convCount30Days);

        var spend24Hours = BuildSpend(rows, window24Hours, defaultModel);
        var spend7Days = BuildSpend(rows, window7Days, defaultModel);
        var spend30Days = BuildSpend(rows, window30Days, defaultModel);
        var spendMtd = BuildSpend(rows, firstOfMonth, defaultModel);

        var outcomes7Days = rows
            .Where(r => r.CreatedAt >= window7Days && !string.IsNullOrEmpty(r.Outcome))
            .GroupBy(r => r.Outcome!, StringComparer.Ordinal)
            .Select(g => new AgentOutcomeBucket(g.Key, g.Count()))
            .ToList();
        var unanswered7DaysCount = outcomes7Days.Sum(b => b.Count);

        var topDocs7Days = rows
            .Where(r => r.CreatedAt >= window7Days)
            .SelectMany(r => r.FetchedDocs)
            .Where(slug => !string.IsNullOrEmpty(slug))
            .GroupBy(CanonicalDocSlug, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AgentTopDoc(g.Key, g.Count()))
            .OrderByDescending(d => d.Count)
            .Take(10)
            .ToList();

        var topUsers7Days = BuildTopUsers(rows, window7Days, settings1, now);

        var balanceUnavailableReason = string.IsNullOrWhiteSpace(anthropicOptions.Value.AdminApiKey)
            ? "Admin API key not configured"
            : "Anthropic does not expose a balance endpoint";

        return new AgentAdminStatusReport(
            Usage24Hours: usage24Hours,
            Usage7Days: usage7Days,
            Usage30Days: usage30Days,
            Spend24Hours: spend24Hours,
            Spend7Days: spend7Days,
            Spend30Days: spend30Days,
            SpendMtd: spendMtd,
            Unanswered7DaysCount: unanswered7DaysCount,
            Outcomes7Days: outcomes7Days,
            TopDocs7Days: topDocs7Days,
            TopUsers7Days: topUsers7Days,
            Retention: retention.Snapshot,
            BalanceUnavailableReason: balanceUnavailableReason,
            SettingsStoreWarm: settings1.UpdatedAt != Instant.MinValue);
    }

    private static string CanonicalDocSlug(string slug)
    {
        const string sectionPrefix = AgentToolNames.FetchSectionDoc + ":";
        return slug.StartsWith(sectionPrefix, StringComparison.Ordinal)
            && AgentSectionKeys.TryResolve(slug[sectionPrefix.Length..], out var section)
                ? sectionPrefix + section
                : slug;
    }

    private static AgentUsageStats BuildUsage(
        IReadOnlyList<AgentStatusMessageRow> rows, Instant since, int conversationCount)
    {
        // Rows are CreatedAt-desc; early-stop once outside `since`.
        long prompt = 0, output = 0, cached = 0;
        var messageCount = 0;
        var durations = new List<int>();
        var uniqueUsers = new HashSet<Guid>();

        foreach (var r in rows)
        {
            if (r.CreatedAt < since) break;
            prompt += r.PromptTokens;
            output += r.OutputTokens;
            cached += r.CachedTokens;
            messageCount++;
            // Completed turns only: user rows carry no duration, and unanswered rows never finished a timed
            // provider turn (a structural 0). Either would drag the average toward half the real figure.
            if (r.Role == AgentRole.Assistant && string.IsNullOrEmpty(r.Outcome))
                durations.Add(r.DurationMs);
            uniqueUsers.Add(r.UserId);
        }

        var cacheBase = prompt + cached;
        var cacheRatio = cacheBase > 0 ? (double)cached / cacheBase : 0.0;
        // Guard on the samples, not messageCount: every row in a window can fail the filter above, and Average()
        // throws on empty.
        var avgMs = durations.Count > 0 ? (int)durations.Average() : 0;
        var p95Ms = Percentile(durations, 0.95);

        return new AgentUsageStats(
            ConversationCount: conversationCount,
            MessageCount: messageCount,
            UniqueUserCount: uniqueUsers.Count,
            PromptTokens: prompt,
            OutputTokens: output,
            CachedTokens: cached,
            CacheHitRatio: cacheRatio,
            AverageTurnMs: avgMs,
            P95TurnMs: p95Ms);
    }

    private static AgentSpendStats BuildSpend(
        IReadOnlyList<AgentStatusMessageRow> rows, Instant since, string defaultModel)
    {
        // Per-message pricing so windows spanning a model change still report correctly.
        decimal input = 0m, output = 0m, cacheRead = 0m;
        foreach (var r in rows)
        {
            if (r.CreatedAt < since) break;
            var model = string.IsNullOrEmpty(r.Model) ? defaultModel : r.Model;
            var per = AgentPricing.Compute(r.PromptTokens, r.OutputTokens, r.CachedTokens, model);
            input += per.InputUsd;
            output += per.OutputUsd;
            cacheRead += per.CacheReadUsd;
        }
        return new AgentSpendStats(input, output, cacheRead, input + output + cacheRead);
    }

    private List<AgentTopUser> BuildTopUsers(
        IReadOnlyList<AgentStatusMessageRow> rows, Instant since,
        AgentSettingsDto agentSettings, Instant now)
    {
        // Rate-limit keys: (UserId, LocalDate, Hour) in UTC — see AgentRateLimitHandler.
        var utcNow = now.InUtc();
        var today = utcNow.Date;
        var hour = utcNow.Hour;

        var counts = new Dictionary<Guid, int>();
        foreach (var r in rows)
        {
            if (r.CreatedAt < since) break;
            counts[r.UserId] = counts.TryGetValue(r.UserId, out var c) ? c + 1 : 1;
        }

        return counts
            .OrderByDescending(kv => kv.Value)
            .Take(10)
            .Select(kv =>
            {
                var snapshot = rateLimit.Get(kv.Key, today, hour);
                var dailyRemaining = Math.Max(0, agentSettings.DailyMessageCap - snapshot.MessagesToday);
                var hourlyRemaining = Math.Max(0, agentSettings.HourlyMessageCap - snapshot.MessagesThisHour);
                return new AgentTopUser(
                    UserId: kv.Key,
                    MessageCount: kv.Value,
                    MessagesTodayRemaining: dailyRemaining,
                    MessagesThisHourRemaining: hourlyRemaining);
            })
            .ToList();
    }

    private static int Percentile(List<int> samples, double p)
    {
        if (samples.Count == 0) return 0;
        // arch:db-sort-ok in-memory percentile over already-materialized list
        samples.Sort();
        var rank = (int)Math.Ceiling(p * samples.Count) - 1;
        if (rank < 0) rank = 0;
        if (rank >= samples.Count) rank = samples.Count - 1;
        return samples[rank];
    }
}
