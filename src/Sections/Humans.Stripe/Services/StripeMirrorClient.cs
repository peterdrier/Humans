using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Humans.Base.Extensions;
using Humans.Stripe.Domain;
using NodaTime;
// `Stripe` would bind to this section inside its namespaces; see StripeService.cs.
using Stripe;

namespace Humans.Stripe.Services;

/// <summary>One Stripe account the mirror reads. Ids are not secret; keys come from env vars only.</summary>
internal sealed class StripeMirrorAccount
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";

    /// <summary>The env var holding this account's own read key. Unset: the org key with <c>Stripe-Context</c>.</summary>
    public string? KeyVariable { get; set; }

    /// <summary>Resolved at startup from <see cref="KeyVariable"/>, or the org key.</summary>
    public string ApiKey { get; set; } = "";

    public bool UsesOrgKey => string.IsNullOrEmpty(KeyVariable);
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

internal sealed class StripeMirrorOptions
{
    public List<StripeMirrorAccount> Accounts { get; set; } = [];
}

/// <summary>Read-only: list and retrieve calls only, whatever scopes the key holds.</summary>
internal interface IStripeMirrorClient
{
    /// <summary>Every balance transaction (sources expanded for search, automatic payouts linked), every payout and the
    /// balance. Throws on any failure or a pager that cannot be trusted: the sweep deletes what a fetch leaves out.</summary>
    Task<StripeAccountFetch> FetchAsync(StripeMirrorAccount account, CancellationToken ct = default);
}

internal sealed record StripeAccountFetch(
    IReadOnlyList<StripeBalanceTransaction> Transactions,
    IReadOnlyList<StripePayout> Payouts,
    IReadOnlyList<StripeBalance> Balances);

internal sealed class StripeMirrorClient(IHttpClient? httpClient = null) : IStripeMirrorClient
{
    private const int PageLimit = 100;

    /// <summary>Throws rather than returning a prefix. 500 pages is 50,000 rows, ten times Tickets 2026.</summary>
    private const int PageSafetyCap = 500;

    /// <summary>Cron does not retry a failed run, so a 429 that outlasts this ladder leaves the mirror stale until tomorrow.</summary>
    private const int RateLimitRetries = 3;

    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    public async Task<StripeAccountFetch> FetchAsync(StripeMirrorAccount account, CancellationToken ct = default)
    {
        if (!account.IsConfigured)
            throw new InvalidOperationException($"Stripe mirror account {account.Name} has no API key.");

        var client = new StripeClient(account.ApiKey, httpClient: httpClient);
        // The org key reaches each account through Stripe-Context; an account's own key needs none. The SDK always
        // sends its pinned Stripe-Version (ApiVersion.Current), which an org key requires.
        RequestOptions Request() => account.UsesOrgKey ? new RequestOptions { StripeContext = account.Id } : new RequestOptions();

        var transactionService = new BalanceTransactionService(client);
        var listed = await AllPagesAsync(after =>
        {
            var options = new BalanceTransactionListOptions { Limit = PageLimit, StartingAfter = after };
            options.AddExpand("data.source");
            return transactionService.ListAsync(options, Request(), ct);
        }, t => t.Id, "balance transactions", ct, item => RequireMirrorFields(item, "balance transaction",
            ["type", "status", "currency", "reporting_category"], ["amount", "fee", "net", "created", "available_on"]));

        var payouts = await AllPagesAsync(
            after => new PayoutService(client).ListAsync(new PayoutListOptions { Limit = PageLimit, StartingAfter = after }, Request(), ct),
            p => p.Id, "payouts", ct, item => RequireMirrorFields(item, "payout",
                ["currency", "status"], ["amount", "created", "arrival_date"], ["automatic"]));

        // Stripe links transactions only to reconcilable automatic payouts; asking for a split payout's secondary part
        // (reconciliation_status not_applicable) is a 400. A paid payout wins over a failed one listing the same row.
        var payoutOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var payout in payouts
                     .Where(p => p.Automatic && !string.Equals(p.ReconciliationStatus, "not_applicable", StringComparison.Ordinal))
                     .OrderBy(p => string.Equals(p.Status, "paid", StringComparison.Ordinal)))
        {
            var ids = await AllPagesAsync(after => transactionService.ListAsync(
                new BalanceTransactionListOptions { Payout = payout.Id, Limit = PageLimit, StartingAfter = after }, Request(), ct),
                t => t.Id, $"payout {payout.Id} transactions", ct);
            foreach (var t in ids) payoutOf[t.Id] = payout.Id;
        }

        var balance = await RetryOnRateLimitAsync(() => new BalanceService(client).GetAsync(Request(), ct), ct);

        return new StripeAccountFetch(
            listed.Select(t => ToTransaction(account.Id, t, payoutOf.GetValueOrDefault(t.Id))).ToList(),
            payouts.Select(p => new StripePayout
            {
                Id = p.Id,
                AccountId = account.Id,
                Amount = p.Amount,
                Currency = (p.Currency ?? "").ToUpperInvariant(),
                Status = p.Status ?? "",
                Automatic = p.Automatic,
                Method = p.Method,
                Created = Instant.FromDateTimeUtc(DateTime.SpecifyKind(p.Created, DateTimeKind.Utc)),
                ArrivalDate = Instant.FromDateTimeUtc(DateTime.SpecifyKind(p.ArrivalDate, DateTimeKind.Utc)),
                BalanceTransactionId = p.BalanceTransactionId,
                FailureCode = p.FailureCode,
                FailureMessage = p.FailureMessage?.Truncate(1000),
                StatementDescriptor = p.StatementDescriptor,
            }).ToList(),
            ToBalances(account.Id, balance));
    }

    private static async Task<List<T>> AllPagesAsync<T>(
        Func<string?, Task<StripeList<T>>> page, Func<T, string> id, string what, CancellationToken ct,
        Action<JsonElement>? validateItem = null)
    {
        var items = new List<T>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        string? after = null;
        for (var n = 1; n <= PageSafetyCap; n++)
        {
            var list = await RetryOnRateLimitAsync(() => page(after), ct);
            if (list?.Data is null) throw new InvalidOperationException($"Stripe {what}: a page without data.");
            // The SDK bool defaults to false when absent; inspect the retained response before completing a sweep.
            using var body = JsonDocument.Parse(list.StripeResponse.Content);
            if (!body.RootElement.TryGetProperty("has_more", out var more)
                || more.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidOperationException($"Stripe {what}: a page without a boolean has_more.");
            if (!body.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"Stripe {what}: a page without a data array.");
            foreach (var item in data.EnumerateArray())
            {
                RequireMirrorFields(item, what, ["id"], []);
                if (!seenIds.Add(item.GetProperty("id").GetString()!))
                    throw new InvalidOperationException($"Stripe {what}: repeated item id.");
                validateItem?.Invoke(item);
            }
            items.AddRange(list.Data);
            if (more.ValueKind == JsonValueKind.False) return items;
            if (list.Data.Count == 0) throw new InvalidOperationException($"Stripe {what}: has_more on an empty page.");
            after = id(list.Data[^1]);
        }
        throw new InvalidOperationException($"Stripe {what}: hit the {PageSafetyCap}-page safety cap.");
    }

    /// <summary>The SDK does not retry a 429. These are all reads, so up to <see cref="RateLimitRetries"/> paced
    /// retries are safe; the next 429 throws and fails the account.</summary>
    private static async Task<T> RetryOnRateLimitAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        for (var retry = 0; ; retry++)
        {
            try
            {
                return await call();
            }
            catch (StripeException ex) when (ex.HttpStatusCode == HttpStatusCode.TooManyRequests && retry < RateLimitRetries)
            {
                await Task.Delay(RateLimitWait(retry, ex.StripeResponse?.Headers?.RetryAfter?.Delta), ct);
            }
        }
    }

    /// <summary>Stripe's <c>Retry-After</c>, else 2 s doubling per retry; 60 s at most.</summary>
    internal static TimeSpan RateLimitWait(int retry, TimeSpan? retryAfter)
    {
        var wait = retryAfter ?? DefaultRetryAfter * (1 << retry);
        return wait > MaxRetryAfter ? MaxRetryAfter : wait;
    }

    private static void RequireMirrorFields(
        JsonElement item, string what, IReadOnlyList<string> textFields, IReadOnlyList<string> integerFields,
        IReadOnlyList<string>? booleanFields = null)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Stripe {what}: expected an object.");
        foreach (var field in textFields)
        {
            var value = Field(item, what, field);
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"Stripe {what}: {field} is {Describe(value)}, not text.");
            if (string.IsNullOrWhiteSpace(value.GetString()))
                throw new InvalidOperationException($"Stripe {what}: {field} is blank.");
        }
        foreach (var field in integerFields)
            if (Field(item, what, field) is var value && (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out _)))
                throw new InvalidOperationException($"Stripe {what}: {field} is {Describe(value)}, not a whole number.");
        foreach (var field in booleanFields ?? [])
            if (Field(item, what, field) is var value && value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidOperationException($"Stripe {what}: {field} is {Describe(value)}, not true or false.");
    }

    private static JsonElement Field(JsonElement item, string what, string field) =>
        item.TryGetProperty(field, out var value)
            ? value
            : throw new InvalidOperationException($"Stripe {what}: {field} is missing.");

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => $"'{value.GetString()}'",
        JsonValueKind.Number => value.GetRawText(),
        _ => value.ValueKind.ToString().ToLowerInvariant(),
    };

    internal static StripeBalanceTransaction ToTransaction(string accountId, BalanceTransaction t, string? payoutId)
    {
        var (paymentIntentId, name, email, metadata) = t.Source switch
        {
            Charge c => (c.PaymentIntentId,
                NonBlank(c.BillingDetails?.Name) ?? Meta(c.Metadata, "name"),
                NonBlank(c.BillingDetails?.Email) ?? NonBlank(c.ReceiptEmail) ?? Meta(c.Metadata, "email_address") ?? Meta(c.Metadata, "email"),
                c.Metadata),
            Refund r => (r.PaymentIntentId, null, null, r.Metadata),
            Dispute d => (d.PaymentIntentId, null, null, d.Metadata),
            _ => (null, null, null, null),
        };

        return new StripeBalanceTransaction
        {
            Id = t.Id,
            AccountId = accountId,
            Type = t.Type ?? "",
            ReportingCategory = t.ReportingCategory ?? "",
            Status = t.Status ?? "",
            Currency = (t.Currency ?? "").ToUpperInvariant(),
            Amount = t.Amount,
            Fee = t.Fee,
            Net = t.Net,
            Created = Instant.FromDateTimeUtc(DateTime.SpecifyKind(t.Created, DateTimeKind.Utc)),
            AvailableOn = Instant.FromDateTimeUtc(DateTime.SpecifyKind(t.AvailableOn, DateTimeKind.Utc)),
            Description = t.Description?.Truncate(1000),
            SourceId = t.SourceId,
            PayoutId = string.Equals(t.Type, "payout", StringComparison.Ordinal) ? t.SourceId : payoutId,
            PaymentIntentId = paymentIntentId,
            CustomerName = name?.Truncate(256),
            CustomerEmail = email?.Truncate(256),
            Metadata = metadata is { Count: > 0 } ? JsonSerializer.Serialize(metadata) : null,
            Raw = RawWithSourceId(t),
        };
    }

    /// <summary>The expanded charge carries card and address details the mirror has no use for; only its id is kept.</summary>
    private static string RawWithSourceId(BalanceTransaction t)
    {
        var element = t.RawJsonElement;
        var raw = JsonNode.Parse(element is { ValueKind: JsonValueKind.Object } e ? e.GetRawText() : t.ToJson())!.AsObject();
        if (raw["source"] is JsonObject) raw["source"] = t.SourceId;
        return raw.ToJsonString();
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? Meta(Dictionary<string, string>? metadata, string key) =>
        metadata is not null && metadata.TryGetValue(key, out var v) ? NonBlank(v) : null;


    private static List<StripeBalance> ToBalances(string accountId, Balance balance)
    {
        var rows = new Dictionary<string, StripeBalance>(StringComparer.Ordinal);
        StripeBalance Row(string currency)
        {
            var key = currency.ToUpperInvariant();
            if (!rows.TryGetValue(key, out var row))
                rows[key] = row = new StripeBalance { AccountId = accountId, Currency = key };
            return row;
        }
        // SDK amounts default to zero when absent; validate the raw buckets before accepting wallet totals.
        using var body = JsonDocument.Parse(balance.StripeResponse.Content);
        foreach (var bucket in new[] { "available", "pending" })
        {
            if (!body.RootElement.TryGetProperty(bucket, out var amounts) || amounts.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"Stripe balance: missing {bucket} array.");
            foreach (var amount in amounts.EnumerateArray())
            {
                if (amount.ValueKind != JsonValueKind.Object
                    || !amount.TryGetProperty("currency", out var currency) || currency.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(currency.GetString())
                    || !amount.TryGetProperty("amount", out var value) || value.ValueKind != JsonValueKind.Number
                    || !value.TryGetInt64(out var minors))
                    throw new InvalidOperationException($"Stripe balance: {bucket} requires an amount and a nonblank currency.");
                var row = Row(currency.GetString()!);
                if (string.Equals(bucket, "available", StringComparison.Ordinal)) row.Available += minors;
                else row.Pending += minors;
            }
        }
        return rows.Values.ToList();
    }
}

/// <summary>Binds <c>Stripe:MirrorAccounts</c> and resolves each account's key from the environment.</summary>
internal static class StripeMirrorConfiguration
{
    public const string OrgKeyVariable = "STRIPE_ORG_READ_KEY";
    public const string AccountsKey = "Stripe:MirrorAccounts";

    public static void Bind(StripeMirrorOptions options, IEnumerable<StripeMirrorAccount> configured)
    {
        var orgKey = Environment.GetEnvironmentVariable(OrgKeyVariable) ?? "";
        foreach (var account in configured.Where(a => !string.IsNullOrWhiteSpace(a.Id)))
        {
            account.ApiKey = account.UsesOrgKey ? orgKey : Environment.GetEnvironmentVariable(account.KeyVariable!) ?? "";
            options.Accounts.Add(account);
        }
    }
}
