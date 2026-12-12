using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Humans.Stripe.Services;
using NSubstitute;
// Compilation-unit level, so this binds to the SDK's global::Stripe; see StripeService.cs.
using Stripe;

namespace Humans.Stripe.Tests.Mirror;

public sealed class StripeMirrorClientTests
{
    [HumansTheory]
    [Xunit.InlineData("")]
    [Xunit.InlineData(" \t")]
    public async Task Fetch_MissingKey_RefusesBeforeSdk(string key)
    {
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = key };
        var fetch = () => new StripeMirrorClient(_http).FetchAsync(account);

        await fetch.Should().ThrowAsync<InvalidOperationException>().WithMessage("Stripe mirror account Tickets has no API key.");
        _http.ReceivedCalls().Should().BeEmpty();
    }

    private readonly IHttpClient _http = Substitute.For<IHttpClient>();
    private readonly List<StripeRequest> _requests = [];

    private const string Charge = """
        {"id":"txn_c","object":"balance_transaction","amount":31500,"available_on":1783555200,"created":1783353748,
         "currency":"eur","description":"Order for Elsewhere","fee":498,"net":31002,"reporting_category":"charge",
         "status":"available","type":"payment",
         "source":{"id":"py_1","object":"charge","payment_intent":"pi_1","receipt_email":null,
           "billing_details":{"email":"buyer@example.org","name":null},
           "payment_method_details":{"type":"card","card":{"last4":"4242"}},
           "metadata":{"name":"Ana Buyer","order_id":"79159110"}}}
        """;

    private const string Payout = """
        {"id":"txn_p","object":"balance_transaction","amount":-31002,"available_on":1784564011,"created":1784564011,
         "currency":"eur","fee":0,"net":-31002,"reporting_category":"payout","status":"available","type":"payout",
         "source":{"id":"po_1","object":"payout","amount":31002,"currency":"eur","status":"paid","automatic":true}}
        """;

    private void Respond(Func<StripeRequest, string> body)
    {
        using var message = new HttpResponseMessage();
        var headers = message.Headers;
        _http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<StripeRequest>();
            _requests.Add(request);
            return new StripeResponse(HttpStatusCode.OK, headers, body(request));
        });
    }

    private static string List(bool hasMore, params string[] items) =>
        $$"""{"object":"list","has_more":{{(hasMore ? "true" : "false")}},"data":[{{string.Join(',', items)}}]}""";

    private static string Route(StripeRequest r)
    {
        var path = r.Uri.AbsolutePath;
        var query = Uri.UnescapeDataString(r.Uri.Query);
        if (path.EndsWith("/balance", StringComparison.Ordinal))
            return """{"object":"balance","available":[{"amount":0,"currency":"eur"}],"pending":[{"amount":0,"currency":"eur"}]}""";
        if (path.EndsWith("/payouts", StringComparison.Ordinal))
            return List(false,
                """{"id":"po_1","object":"payout","amount":31002,"currency":"eur","status":"paid","automatic":true,"reconciliation_status":"completed","arrival_date":1784592000,"created":1784564011}""",
                // A split payout's secondary part: Stripe answers 400 to a breakdown request for it.
                """{"id":"po_2","object":"payout","amount":5,"currency":"eur","status":"paid","automatic":true,"reconciliation_status":"not_applicable","arrival_date":1784592000,"created":1784564011}""");
        if (query.Contains("payout=po_1", StringComparison.Ordinal))
            return List(false, """{"id":"txn_c","object":"balance_transaction"}""", """{"id":"txn_p","object":"balance_transaction"}""");
        return query.Contains("starting_after=txn_c", StringComparison.Ordinal) ? List(false, Payout) : List(true, Charge);
    }

    public enum MirrorList { Transactions, Payouts }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Fetch_RepeatedItemIds_IsNotPublished(bool acrossPages)
    {
        var targetCalls = 0;
        string? repeatedItem = null;
        Respond(r =>
        {
            var path = r.Uri.AbsolutePath;
            var query = Uri.UnescapeDataString(r.Uri.Query);
            var isTarget = path.EndsWith("/balance_transactions", StringComparison.Ordinal)
                && !query.Contains("payout=", StringComparison.Ordinal);
            if (!isTarget) return Route(r);
            targetCalls++;
            repeatedItem ??= JsonNode.Parse(Route(r))!["data"]!.AsArray()[0]!.ToJsonString();
            return acrossPages
                ? List(targetCalls == 1, repeatedItem)
                : List(false, repeatedItem, repeatedItem);
        });
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var act = () => new StripeMirrorClient(_http).FetchAsync(account);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*repeated*id*");
        targetCalls.Should().Be(acrossPages ? 2 : 1);
    }

    [HumansTheory]
    [Xunit.InlineData(MirrorList.Transactions, "id")]
    [Xunit.InlineData(MirrorList.Transactions, "type")]
    [Xunit.InlineData(MirrorList.Transactions, "status")]
    [Xunit.InlineData(MirrorList.Transactions, "currency")]
    [Xunit.InlineData(MirrorList.Transactions, "reporting_category")]
    [Xunit.InlineData(MirrorList.Transactions, "amount")]
    [Xunit.InlineData(MirrorList.Transactions, "fee")]
    [Xunit.InlineData(MirrorList.Transactions, "net")]
    [Xunit.InlineData(MirrorList.Transactions, "created")]
    [Xunit.InlineData(MirrorList.Transactions, "available_on")]
    [Xunit.InlineData(MirrorList.Payouts, "id")]
    [Xunit.InlineData(MirrorList.Payouts, "currency")]
    [Xunit.InlineData(MirrorList.Payouts, "status")]
    [Xunit.InlineData(MirrorList.Payouts, "amount")]
    [Xunit.InlineData(MirrorList.Payouts, "created")]
    [Xunit.InlineData(MirrorList.Payouts, "arrival_date")]
    [Xunit.InlineData(MirrorList.Payouts, "automatic")]
    public async Task Fetch_IncompleteRecords_AreNotDefaulted(MirrorList list, string field)
    {
        Respond(request =>
        {
            var payload = Route(request);
            var path = list == MirrorList.Payouts ? "/payouts" : "/balance_transactions";
            if (!request.Uri.AbsolutePath.EndsWith(path, StringComparison.Ordinal)
                || request.Uri.Query.Contains("payout=", StringComparison.Ordinal)) return payload;
            var body = JsonNode.Parse(payload)!.AsObject();
            body["has_more"] = false;
            body["data"]!.AsArray()[0]!.AsObject().Remove(field);
            return body.ToJsonString();
        });
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var fetch = () => new StripeMirrorClient(_http).FetchAsync(account);

        await fetch.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{field}*");
    }

    [HumansFact]
    public async Task Fetch_OrgKey_ReadsEveryPage()
    {
        Respond(Route);
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var fetch = await new StripeMirrorClient(_http).FetchAsync(account);

        _requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
        _requests.Should().OnlyContain(r => string.Equals(r.StripeHeaders["Stripe-Context"], "acct_t", StringComparison.Ordinal));
        _requests.Should().OnlyContain(r => !string.IsNullOrEmpty(r.StripeHeaders["Stripe-Version"]));
        fetch.Transactions.Select(t => t.Id).Should().Equal("txn_c", "txn_p");

        var charge = fetch.Transactions[0];
        charge.Should().Match<Domain.StripeBalanceTransaction>(t =>
            t.Amount == 31500 && t.Fee == 498 && t.Net == 31002);
        new[] { charge.AccountId, charge.Currency, charge.SourceId, charge.PaymentIntentId, charge.PayoutId, charge.CustomerName, charge.CustomerEmail }
            .Should().Equal("acct_t", "EUR", "py_1", "pi_1", "po_1", "Ana Buyer", "buyer@example.org");
        charge.Metadata.Should().Contain("79159110");
        charge.Raw.Should().Contain("\"source\":\"py_1\"").And.NotContain("4242", "card details are not mirrored");
        fetch.Transactions[1].PayoutId.Should().Be("po_1");
        fetch.Payouts.Select(p => p.Id).Should().Equal("po_1", "po_2");
        _requests.Should().NotContain(r => r.Uri.Query.Contains("po_2", StringComparison.Ordinal),
            "a non-reconcilable payout is mirrored but never broken down");
        fetch.Balances.Single().Currency.Should().Be("EUR");
    }

    [HumansTheory]
    [Xunit.InlineData("", "receipt@example.org", "metadata@example.org", "receipt@example.org")]
    [Xunit.InlineData("  ", " ", "metadata@example.org", "metadata@example.org")]
    [Xunit.InlineData("", "", " ", "legacy@example.org")]
    public async Task Fetch_BlankBillingValues_UseReceiptDetails(
        string blank, string receipt, string metadataAddress, string expectedEmail)
    {
        static string Encode(string value) => System.Text.Json.JsonSerializer.Serialize(value);
        Respond(r => Route(r)
            .Replace("\"name\":null", "\"name\":" + Encode(blank), StringComparison.Ordinal)
            .Replace("\"buyer@example.org\"", Encode(blank), StringComparison.Ordinal)
            .Replace("\"receipt_email\":null", "\"receipt_email\":" + Encode(receipt), StringComparison.Ordinal)
            .Replace("\"name\":\"Ana Buyer\"", "\"name\":\"Ana Buyer\",\"email_address\":" + Encode(metadataAddress)
                + ",\"email\":\"legacy@example.org\"", StringComparison.Ordinal));
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var fetch = await new StripeMirrorClient(_http).FetchAsync(account);

        var charge = fetch.Transactions.Single(t => string.Equals(t.Id, "txn_c", StringComparison.Ordinal));
        charge.CustomerName.Should().Be("Ana Buyer");
        charge.CustomerEmail.Should().Be(expectedEmail);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Fetch_BoundedFields_KeepWholeUnicodeCharacters(bool pairFits)
    {
        var namePrefix = new string('n', pairFits ? 254 : 255);
        var descriptionPrefix = new string('d', pairFits ? 998 : 999);
        var name = System.Text.Json.JsonSerializer.Serialize(namePrefix + "😀tail");
        var description = System.Text.Json.JsonSerializer.Serialize(descriptionPrefix + "😀tail");
        Respond(r => Route(r)
            .Replace("\"Order for Elsewhere\"", description, StringComparison.Ordinal)
            .Replace("\"Ana Buyer\"", name, StringComparison.Ordinal)
            .Replace("\"buyer@example.org\"", name, StringComparison.Ordinal)
            .Replace("\"reconciliation_status\":\"completed\"",
                "\"reconciliation_status\":\"completed\",\"failure_message\":" + description, StringComparison.Ordinal));
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var fetch = await new StripeMirrorClient(_http).FetchAsync(account);

        var charge = fetch.Transactions[0];
        var suffix = pairFits ? "😀" : "";
        charge.CustomerName.Should().Be(namePrefix + suffix);
        charge.CustomerEmail.Should().Be(namePrefix + suffix);
        charge.Description.Should().Be(descriptionPrefix + suffix);
        fetch.Payouts[0].FailureMessage.Should().Be(descriptionPrefix + suffix);
        var encoder = new System.Text.UTF8Encoding(false, true);
        foreach (var value in new[] { charge.CustomerName, charge.CustomerEmail, charge.Description, fetch.Payouts[0].FailureMessage })
        {
            var encode = () => encoder.GetBytes(value!);
            encode.Should().NotThrow();
        }
    }

    [HumansFact]
    public async Task Fetch_AccountOwnKey_SendsNoStripeContext()
    {
        Respond(Route);
        var account = new StripeMirrorAccount { Name = "ICE", Id = "acct_i", KeyVariable = "STRIPE_ICE_READ_KEY", ApiKey = "rk_live_ice" };

        await new StripeMirrorClient(_http).FetchAsync(account);

        _requests.Should().NotBeEmpty().And.OnlyContain(r => !r.StripeHeaders.ContainsKey("Stripe-Context"));
    }

    [HumansTheory]
    [Xunit.InlineData(1)]
    [Xunit.InlineData(2)]
    [Xunit.InlineData(3)]
    public async Task Fetch_RateLimitedPage_RetriesUpToThreeTimes(int rateLimited)
    {
        RateLimitPayouts(rateLimited, TimeSpan.Zero);
        var account = new StripeMirrorAccount { Name = "Buses", Id = "acct_b", ApiKey = "sk_org_test" };

        (await new StripeMirrorClient(_http).FetchAsync(account)).Payouts.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task Fetch_FourthRateLimit_Throws()
    {
        RateLimitPayouts(4, TimeSpan.Zero);
        var account = new StripeMirrorAccount { Name = "Buses", Id = "acct_b", ApiKey = "sk_org_test" };

        var fetch = () => new StripeMirrorClient(_http).FetchAsync(account);

        await fetch.Should().ThrowAsync<StripeException>().Where(e => e.HttpStatusCode == HttpStatusCode.TooManyRequests);
        _requests.Count(r => r.Uri.AbsolutePath.EndsWith("/payouts", StringComparison.Ordinal)).Should().Be(4);
    }

    [HumansFact]
    public async Task Fetch_CancelledDuringRateLimitWait_StopsRetrying()
    {
        using var cts = new CancellationTokenSource();
        RateLimitPayouts(1, TimeSpan.FromSeconds(60), cts.Cancel);
        var account = new StripeMirrorAccount { Name = "Buses", Id = "acct_b", ApiKey = "sk_org_test" };

        var fetch = () => new StripeMirrorClient(_http).FetchAsync(account, cts.Token);

        await fetch.Should().ThrowAsync<OperationCanceledException>();
        _requests.Count(r => r.Uri.AbsolutePath.EndsWith("/payouts", StringComparison.Ordinal)).Should().Be(1);
    }

    [HumansTheory]
    [Xunit.InlineData(0, null, 2)]
    [Xunit.InlineData(1, null, 4)]
    [Xunit.InlineData(2, null, 8)]
    [Xunit.InlineData(0, 5, 5)]
    [Xunit.InlineData(2, 300, 60)]
    public void RateLimitWait_PrefersRetryAfterElseDoubles(int retry, int? retryAfterSeconds, int expectedSeconds) =>
        StripeMirrorClient.RateLimitWait(retry, retryAfterSeconds is { } s ? TimeSpan.FromSeconds(s) : null)
            .Should().Be(TimeSpan.FromSeconds(expectedSeconds));

    /// <summary>The first <paramref name="times"/> payout pages answer 429; <paramref name="onLimit"/> runs on each.</summary>
    private void RateLimitPayouts(int times, TimeSpan retryAfter, Action? onLimit = null)
    {
        using var limited = new HttpResponseMessage();
        limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
        var limitedHeaders = limited.Headers;
        using var ok = new HttpResponseMessage();
        var okHeaders = ok.Headers;
        var left = times;
        _http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<StripeRequest>();
            _requests.Add(request);
            if (!request.Uri.AbsolutePath.EndsWith("/payouts", StringComparison.Ordinal) || left-- <= 0)
                return new StripeResponse(HttpStatusCode.OK, okHeaders, Route(request));
            onLimit?.Invoke();
            return new StripeResponse(HttpStatusCode.TooManyRequests, limitedHeaders,
                """{"error":{"type":"invalid_request_error","message":"Request rate limit exceeded."}}""");
        });
    }

    [HumansTheory]
    [Xunit.InlineData("""{"object":"balance","pending":[]}""")]
    [Xunit.InlineData("""{"object":"balance","available":[]}""")]
    [Xunit.InlineData("""{"object":"balance","available":null,"pending":[]}""")]
    [Xunit.InlineData("""{"object":"balance","available":[],"pending":null}""")]
    [Xunit.InlineData("""{"object":"balance","available":[{"currency":"eur"}],"pending":[]}""")]
    [Xunit.InlineData("""{"object":"balance","available":[],"pending":[{"currency":"eur"}]}""")]
    [Xunit.InlineData("""{"object":"balance","available":[{"amount":25,"currency":""}],"pending":[]}""")]
    [Xunit.InlineData("""{"object":"balance","available":[],"pending":[{"amount":25,"currency":"  "}]}""")]
    public async Task Fetch_IncompleteWalletBalance_IsNotPublished(string body)
    {
        Respond(r => r.Uri.AbsolutePath.EndsWith("/balance", StringComparison.Ordinal) ? body : Route(r));
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var act = () => new StripeMirrorClient(_http).FetchAsync(account);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*balance*");
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Fetch_CompleteWalletBuckets_KeepSignedAmounts(bool empty)
    {
        var body = empty
            ? """{"object":"balance","available":[],"pending":[]}"""
            : """{"object":"balance","available":[{"amount":0,"currency":"eur"},{"amount":-50,"currency":"usd"}],"pending":[{"amount":25,"currency":"EUR"},{"amount":0,"currency":"usd"}]}""";
        Respond(r => r.Uri.AbsolutePath.EndsWith("/balance", StringComparison.Ordinal) ? body : Route(r));
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var fetch = await new StripeMirrorClient(_http).FetchAsync(account);

        if (empty)
        {
            fetch.Balances.Should().BeEmpty();
            return;
        }
        fetch.Balances.Should().HaveCount(2);
        fetch.Balances.Single(b => string.Equals(b.Currency, "EUR", StringComparison.Ordinal))
            .Should().Match<Domain.StripeBalance>(b => b.Available == 0 && b.Pending == 25);
        fetch.Balances.Single(b => string.Equals(b.Currency, "USD", StringComparison.Ordinal))
            .Should().Match<Domain.StripeBalance>(b => b.Available == -50 && b.Pending == 0);
    }

    [HumansFact]
    public async Task Fetch_MissingCompletionMetadata_IsNotPublished()
    {
        var targetCalls = 0;
        Respond(r =>
        {
            var path = r.Uri.AbsolutePath;
            var query = Uri.UnescapeDataString(r.Uri.Query);
            var isTarget = path.EndsWith("/balance_transactions", StringComparison.Ordinal)
                && !query.Contains("payout=", StringComparison.Ordinal);
            if (!isTarget) return Route(r);
            return ++targetCalls == 1
                ? Route(r).Replace("\"has_more\":false", "\"has_more\":true", StringComparison.Ordinal)
                : """{"object":"list","data":[]}""";
        });
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var act = () => new StripeMirrorClient(_http).FetchAsync(account);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*boolean has_more*");
        targetCalls.Should().Be(2);
    }

    [HumansFact]
    public async Task Fetch_EndlessPager_Throws()
    {
        Respond(r => r.Uri.AbsolutePath.EndsWith("/balance_transactions", StringComparison.Ordinal) ? List(true) : List(false));
        var account = new StripeMirrorAccount { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_test" };

        var act = () => new StripeMirrorClient(_http).FetchAsync(account);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*has_more on an empty page*");
    }
}
