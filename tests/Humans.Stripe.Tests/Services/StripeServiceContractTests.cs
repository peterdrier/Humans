using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Humans.Stripe.Contracts;
using Humans.Stripe.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using NSubstitute;
// Compilation-unit level, so this binds to the SDK's global::Stripe rather than to the
// enclosing Humans.Stripe section namespace. See StripeService.cs.
using Stripe;

namespace Humans.Stripe.Tests.Services;

/// <summary>
/// A read returns <c>null</c> for the cases the section checks and propagates everything else; the
/// write throws. A read that throws where its siblings return null is the defect these tests catch.
/// </summary>
public class StripeServiceContractTests
{
    [HumansTheory]
    [InlineData("")]
    [InlineData(" \t")]
    public async Task ApiKeys_Missing_DisableCalls(string key)
    {
        using var assertions = new AwesomeAssertions.Execution.AssertionScope();
        var settings = new StripeSettings { TicketsKey = key, StoreKey = key, WebhookRegistrarKey = key };
        var http = Substitute.For<IHttpClient>();
        var service = new StripeService(Options.Create(settings), new CapturingLogger<StripeService>(), http);
        service.IsConfigured.Should().BeFalse();
        service.IsStoreCheckoutConfigured.Should().BeFalse();
        settings.IsWebhookRegistrarConfigured.Should().BeFalse();
        (await service.GetPaymentDetailsAsync("pi_test_x")).Should().BeNull();
        (await service.ListStoreCheckoutSessionsAsync()).Should().BeNull();
        var create = () => service.CreateCheckoutSessionAsync(Guid.NewGuid(), 1m, "https://humans.test/success", "https://humans.test/cancel",
            null, "Order");
        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("Stripe Store key is not configured.");
        http.ReceivedCalls().Should().BeEmpty();
    }

    private const string TestWebhookSecret = "whsec_test_humans_section_doctor_secret";

    private static (StripeService Service, CapturingLogger<StripeService> Log) Build(
        Action<StripeSettings>? configure = null)
    {
        var settings = new StripeSettings();
        configure?.Invoke(settings);
        var log = new CapturingLogger<StripeService>();
        return (new StripeService(Options.Create(settings), log), log);
    }

    [HumansFact]
    public async Task GetPaymentDetails_TicketsKeyUnset_ReturnsNull()
    {
        var (svc, log) = Build();

        var result = await svc.GetPaymentDetailsAsync("pi_test_x");

        result.Should().BeNull();
        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public async Task PaymentDetails_FeesPending_RecordsNoZero()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        const string pending = """
                               {"id":"pi_async","object":"payment_intent","latest_charge":{
                                 "id":"ch_async","object":"charge","payment_method_details":{"type":"card","card":{"brand":"visa"}},
                                 "balance_transaction":null}}
                               """;
        const string captured = """
                                {"id":"pi_async","object":"payment_intent","latest_charge":{
                                  "id":"ch_async","object":"charge","payment_method_details":{"type":"card","card":{"brand":"visa"}},
                                  "balance_transaction":{"id":"txn_async","object":"balance_transaction","currency":"eur",
                                    "fee_details":[{"type":"stripe_fee","amount":123,"currency":"eur"},{"type":"application_fee","amount":45,"currency":"eur"}]}}}
                                """;
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(
            new StripeResponse(HttpStatusCode.OK, headers.Headers, pending),
            new StripeResponse(HttpStatusCode.OK, headers.Headers, captured));
        var service = new StripeService(Options.Create(new StripeSettings { TicketsKey = "sk_test_fees" }),
            new CapturingLogger<StripeService>(), http);

        (await service.GetPaymentDetailsAsync("pi_async")).Should().BeNull();
        var available = await service.GetPaymentDetailsAsync("pi_async");

        available.Should().NotBeNull();
        available.StripeFee.Should().Be(1.23m);
        available.ApplicationFee.Should().Be(0.45m);
        available.PaymentMethod.Should().Be("card");
        available.PaymentMethodDetail.Should().Be("visa");
    }

    [HumansFact]
    public async Task PaymentDetails_ExplicitZeroFees_AreKept()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        const string payload = """
                               {"id":"pi_zero","object":"payment_intent","latest_charge":{
                                 "id":"ch_zero","object":"charge","payment_method_details":{"type":"card"},
                                 "balance_transaction":{"id":"txn_zero","object":"balance_transaction","currency":"eur","fee_details":[]}}}
                               """;
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StripeResponse(HttpStatusCode.OK, headers.Headers, payload));
        var service = new StripeService(Options.Create(new StripeSettings { TicketsKey = "sk_test_fees" }),
            new CapturingLogger<StripeService>(), http);

        var available = await service.GetPaymentDetailsAsync("pi_zero");

        available.Should().NotBeNull();
        available.StripeFee.Should().Be(0m);
        available.ApplicationFee.Should().Be(0m);
    }

    [HumansFact]
    public async Task PaymentDetails_FeesCoverTotal_LogsNothing()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        const string payload = """
                               {"id":"pi_all","object":"payment_intent","latest_charge":{
                                 "id":"ch_all","object":"charge","payment_method_details":{"type":"card"},
                                 "balance_transaction":{"id":"txn_all","object":"balance_transaction","currency":"eur","fee":214,
                                   "fee_details":[{"type":"stripe_fee","amount":100,"currency":"eur"},
                                                  {"type":"payment_method_passthrough_fee","amount":20,"currency":"eur"},
                                                  {"type":"application_fee","amount":45,"currency":"eur"},
                                                  {"type":"tax","amount":25,"currency":"eur"},
                                                  {"type":"withheld_tax","amount":24,"currency":"eur"}]}}}
                               """;
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StripeResponse(HttpStatusCode.OK, headers.Headers, payload));
        var log = new CapturingLogger<StripeService>();
        var service = new StripeService(Options.Create(new StripeSettings { TicketsKey = "sk_test_fees" }), log, http);

        var details = await service.GetPaymentDetailsAsync("pi_all");

        details.Should().NotBeNull();
        details.StripeFee.Should().Be(1.20m);
        details.ApplicationFee.Should().Be(0.45m);
        details.FeeTax.Should().Be(0.25m);
        details.WithheldTax.Should().Be(0.24m);
        log.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public async Task PaymentDetails_UnknownFeeType_Warns()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        const string payload = """
                               {"id":"pi_new","object":"payment_intent","latest_charge":{
                                 "id":"ch_new","object":"charge","payment_method_details":{"type":"card"},
                                 "balance_transaction":{"id":"txn_new","object":"balance_transaction","currency":"eur","fee":150,
                                   "fee_details":[{"type":"stripe_fee","amount":100,"currency":"eur"},
                                                  {"type":"some_future_fee","amount":50,"currency":"eur"}]}}}
                               """;
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StripeResponse(HttpStatusCode.OK, headers.Headers, payload));
        var log = new CapturingLogger<StripeService>();
        var service = new StripeService(Options.Create(new StripeSettings { TicketsKey = "sk_test_fees" }), log, http);

        var details = await service.GetPaymentDetailsAsync("pi_new");

        details.Should().NotBeNull();
        details.StripeFee.Should().Be(1.00m);
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("pi_new"));
    }

    [HumansTheory]
    [InlineData("transaction", null, true)]
    [InlineData("transaction", null, false)]
    [InlineData("transaction", "", false)]
    [InlineData("transaction", "usd", false)]
    [InlineData("transaction", "eur", false)]
    [InlineData("transaction", "EUR", false)]
    [InlineData("stripe_fee", null, true)]
    [InlineData("stripe_fee", null, false)]
    [InlineData("stripe_fee", "", false)]
    [InlineData("stripe_fee", "usd", false)]
    [InlineData("stripe_fee", "eur", false)]
    [InlineData("stripe_fee", "EUR", false)]
    [InlineData("application_fee", null, true)]
    [InlineData("application_fee", null, false)]
    [InlineData("application_fee", "", false)]
    [InlineData("application_fee", "usd", false)]
    [InlineData("application_fee", "eur", false)]
    [InlineData("application_fee", "EUR", false)]
    public async Task PaymentDetails_NonEuroFee_IsRejected(string target, string? currency, bool omitted)
    {
        var payload = JsonNode.Parse("""
                                     {"id":"pi_currency","object":"payment_intent","status":"succeeded","currency":"eur","latest_charge":{
                                       "id":"ch_currency","object":"charge","currency":"eur","payment_method_details":{"type":"card"},
                                       "balance_transaction":{"id":"txn_currency","object":"balance_transaction","currency":"eur",
                                         "fee_details":[{"type":"stripe_fee","amount":123,"currency":"eur"},{"type":"application_fee","amount":45,"currency":"eur"}]}}}
                                     """)!;
        var transaction = payload["latest_charge"]!["balance_transaction"]!.AsObject();
        var fees = transaction["fee_details"]!.AsArray();
        var field = target switch
        {
            "transaction" => transaction,
            "stripe_fee" => fees[0]!.AsObject(),
            _ => fees[1]!.AsObject()
        };
        if (omitted) field.Remove("currency");
        else field["currency"] = currency;
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StripeResponse(HttpStatusCode.OK, headers.Headers, payload.ToJsonString()));
        var service = new StripeService(Options.Create(new StripeSettings { TicketsKey = "sk_test_fees" }),
            new CapturingLogger<StripeService>(), http);
        var read = () => service.GetPaymentDetailsAsync("pi_currency");

        if (!omitted && string.Equals(currency, "eur", StringComparison.OrdinalIgnoreCase))
        {
            var details = await read();
            details.Should().NotBeNull();
            details.StripeFee.Should().Be(1.23m);
            details.ApplicationFee.Should().Be(0.45m);
        }
        else
            await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("*EUR*");
    }

    [HumansFact]
    public async Task ListStoreCheckoutSessions_StoreKeyUnset_ReturnsNull()
    {
        var (svc, log) = Build();

        var result = await svc.ListStoreCheckoutSessionsAsync();

        // Null and empty mean different things here: empty is "Stripe has no sessions", which
        // would let reconciliation flag every recorded payment as an orphan.
        result.Should().BeNull();
        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public void ParseStoreCheckoutEvent_SecretUnset_ReturnsNull()
    {
        var (svc, log) = Build();

        svc.ParseStoreCheckoutEvent(SessionPayload("checkout.session.completed"), "t=1,v1=deadbeef")
            .Should().BeNull();
        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public void ParseStoreCheckoutEvent_InvalidSignature_ReturnsNull()
    {
        var (svc, _) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);
        var payload = SessionPayload("checkout.session.completed");

        // A correctly-shaped header signed with the wrong secret, and a header that is
        // not a signature at all. Neither may produce a parsed event.
        svc.ParseStoreCheckoutEvent(payload, Sign(payload, "whsec_wrong_secret")).Should().BeNull();
        svc.ParseStoreCheckoutEvent(payload, "not-a-signature").Should().BeNull();
    }

    [HumansTheory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"object\":\"v2.core.event\"}")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"evt_invalid\",\"type\":\"checkout.session.completed\",\"data\":null}")]
    [InlineData("{\"type\":\"checkout.session.completed\",\"data\":{\"object\":{\"object\":\"checkout.session\",\"id\":\"cs_test\",\"currency\":\"eur\"}}}")]
    [InlineData("{\"id\":\"evt_invalid\",\"type\":\"checkout.session.completed\",\"data\":{\"object\":{\"object\":\"customer\",\"id\":\"cus_private\"}}}")]
    public void ParseStoreCheckoutEvent_MalformedPayload_ReturnsNull(string payload)
    {
        var (svc, log) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);

        svc.ParseStoreCheckoutEvent(payload, Sign(payload, TestWebhookSecret)).Should().BeNull();

        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData("-0.01")]
    [InlineData(-100)]
    public async Task CreateCheckoutSession_NonPositiveAmount_IsRejected(decimal amountEur)
    {
        var (svc, _) = Build(s => s.StoreKey = "sk_test_store");

        var act = () => svc.CreateCheckoutSessionAsync(
            Guid.NewGuid(), amountEur, "https://x/ok", "https://x/no", null, "Order");

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [HumansFact]
    public async Task CreateCheckoutSession_StoreKeyUnset_IsRejected()
    {
        var (svc, _) = Build();

        var act = () => svc.CreateCheckoutSessionAsync(
            Guid.NewGuid(), 10m, "https://x/ok", "https://x/no", null, "Order");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [HumansTheory]
    [InlineData("checkout.session.completed", StoreCheckoutEventKind.CheckoutSessionCompleted)]
    [InlineData("checkout.session.async_payment_succeeded", StoreCheckoutEventKind.CheckoutSessionAsyncPaymentSucceeded)]
    [InlineData("checkout.session.async_payment_failed", StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed)]
    [InlineData("checkout.session.expired", StoreCheckoutEventKind.CheckoutSessionExpired)]
    [InlineData("customer.created", StoreCheckoutEventKind.Other)]
    public void ParseStoreCheckoutEvent_SubscribedEvents_AreCategorized(
        string stripeEventType, StoreCheckoutEventKind expected)
    {
        var (svc, _) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);
        var payload = SessionPayload(stripeEventType);

        svc.ParseStoreCheckoutEvent(payload, Sign(payload, TestWebhookSecret))!
            .Kind.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData("eur")]
    [InlineData("EUR")]
    public void ParseStoreCheckoutEvent_Valid_ProjectsOrderFields(string currency)
    {
        var (svc, _) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);
        var orderId = Guid.NewGuid();
        var document = JsonNode.Parse(SessionPayload("checkout.session.completed", orderId))!;
        var session = document["data"]!["object"]!;
        session["currency"] = currency;
        session["presentment_details"] = new JsonObject
        {
            ["presentment_amount"] = 2199,
            ["presentment_currency"] = "usd",
        };
        var payload = document.ToJsonString();

        var parsed = svc.ParseStoreCheckoutEvent(payload, Sign(payload, TestWebhookSecret));

        parsed.Should().NotBeNull();
        parsed.EventId.Should().Be("evt_test_x");
        parsed.Session.Should().NotBeNull();
        parsed.Session!.SessionId.Should().Be("cs_test_x");
        parsed.Session.OrderId.Should().Be(orderId);
        parsed.Session.PaymentIntentId.Should().Be("pi_test_x");
        parsed.Session.AmountEur.Should().Be(19.99m);
        parsed.Session.PaymentStatus.Should().Be("paid");
    }

    [HumansTheory]
    [InlineData("usd", true)]
    [InlineData("jpy", true)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("", true)]
    public void ParseStoreCheckoutEvent_NonEuroCurrency_IsRejected(string? currency, bool present)
    {
        var (svc, _) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);
        var document = JsonNode.Parse(SessionPayload("checkout.session.completed"))!;
        var session = document["data"]!["object"]!.AsObject();
        if (present) session["currency"] = currency;
        else session.Remove("currency");
        var payload = document.ToJsonString();

        svc.ParseStoreCheckoutEvent(payload, Sign(payload, TestWebhookSecret)).Should().BeNull();
    }

    [HumansFact]
    public void ParseStoreCheckoutEvent_UnusableMetadata_HasNullOrderId()
    {
        var (svc, _) = Build(s => s.StoreWebhookSecret = TestWebhookSecret);

        // Missing key, and a value that is not a Guid. Both must yield null rather than a
        // wrong order id -- the caller cannot tell a mis-parsed id from a real one.
        foreach (var metadata in new[] { "{}", """{"humans_store_order_id":"not-a-guid"}""" })
        {
            var payload = SessionPayload("checkout.session.completed", metadataJson: metadata);
            svc.ParseStoreCheckoutEvent(payload, Sign(payload, TestWebhookSecret))!
                .Session!.OrderId.Should().BeNull();
        }
    }

    private const string PermissionErrorBody =
        """{"error":{"type":"invalid_request_error","code":"permission_error","message":"key lacks scope"}}""";

    private static StripeService Answering(StripeSettings settings, HttpStatusCode status, string body)
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StripeResponse(status, headers.Headers, body));
        return new StripeService(Options.Create(settings), new CapturingLogger<StripeService>(), http);
    }

    [HumansFact]
    public async Task Reads_KeyLacksScope_ReturnNull()
    {
        var tickets = Answering(new StripeSettings { TicketsKey = "rk_test_t" }, HttpStatusCode.Forbidden, PermissionErrorBody);
        var store = Answering(new StripeSettings { StoreKey = "rk_test_s" }, HttpStatusCode.Forbidden, PermissionErrorBody);

        (await tickets.GetPaymentDetailsAsync("pi_x")).Should().BeNull();
        (await store.ListStoreCheckoutSessionsAsync()).Should().BeNull();
    }

    [HumansTheory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limit_error")]
    [InlineData(HttpStatusCode.InternalServerError, "api_error")]
    public async Task Calls_OtherStripeFailure_Throw(HttpStatusCode status, string type)
    {
        var body = $$$"""{"error":{"type":"{{{type}}}","message":"boom"}}""";
        var settings = new StripeSettings { TicketsKey = "rk_test_t", StoreKey = "rk_test_s" };

        var paymentDetails = () => Answering(settings, status, body).GetPaymentDetailsAsync("pi_x");
        var list = () => Answering(settings, status, body).ListStoreCheckoutSessionsAsync();
        var create = () => Answering(settings, status, body).CreateCheckoutSessionAsync(
            Guid.NewGuid(), 10m, "https://x/ok", "https://x/no", null, "Order");

        await paymentDetails.Should().ThrowAsync<StripeException>();
        await list.Should().ThrowAsync<StripeException>();
        await create.Should().ThrowAsync<StripeException>();
    }

    [HumansFact]
    public async Task CreateCheckoutSession_PermissionError_Rethrows()
    {
        var svc = Answering(new StripeSettings { StoreKey = "rk_test_s" }, HttpStatusCode.Forbidden, PermissionErrorBody);

        var act = () => svc.CreateCheckoutSessionAsync(
            Guid.NewGuid(), 10m, "https://x/ok", "https://x/no", null, "Order");

        await act.Should().ThrowAsync<StripeException>();
    }

    [HumansFact]
    public async Task CreateCheckoutSession_SupersededCompleted_OpensNoReplacement()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(
            new StripeResponse(HttpStatusCode.BadRequest, headers.Headers,
                """{"error":{"type":"invalid_request_error","message":"Only open sessions can be expired."}}"""),
            new StripeResponse(HttpStatusCode.OK, headers.Headers,
                """{"id":"cs_paid","object":"checkout.session","status":"complete","currency":"eur","amount_total":2000,"created":1750000000}"""));
        var svc = new StripeService(Options.Create(new StripeSettings { StoreKey = "rk_test_s" }),
            new CapturingLogger<StripeService>(), http);

        var result = await svc.CreateCheckoutSessionAsync(Guid.NewGuid(), 30m, "https://x/ok", "https://x/no", null,
            "Order", checkoutAttemptId: Guid.NewGuid(), supersededSessionId: "cs_paid");

        result.SessionId.Should().Be("cs_paid");
        result.Status.Should().Be("complete");
        result.Url.Should().BeNull();
        await http.Received(2).MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateCheckoutSession_ReplayedAttempt_ReturnsLiveState()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(
            new StripeResponse(HttpStatusCode.OK, headers.Headers,
                """{"id":"cs_replay","object":"checkout.session","status":"open","url":"https://pay.test/x","currency":"eur","amount_total":2000,"created":1750000000}"""),
            new StripeResponse(HttpStatusCode.OK, headers.Headers,
                """{"id":"cs_replay","object":"checkout.session","status":"expired","currency":"eur","amount_total":2000,"created":1750000000}"""));
        var svc = new StripeService(Options.Create(new StripeSettings { StoreKey = "rk_test_s" }),
            new CapturingLogger<StripeService>(), http);

        var result = await svc.CreateCheckoutSessionAsync(Guid.NewGuid(), 20m, "https://x/ok", "https://x/no", null,
            "Order", checkoutAttemptId: Guid.NewGuid());

        result.Status.Should().Be("expired");
        result.Url.Should().BeNull();
    }

    [HumansFact]
    public async Task PaymentDetails_IntentNoCharge_ReturnsNull()
    {
        var svc = Answering(new StripeSettings { TicketsKey = "rk_test_t" }, HttpStatusCode.OK,
            """{"id":"pi_none","object":"payment_intent","latest_charge":null}""");

        (await svc.GetPaymentDetailsAsync("pi_none")).Should().BeNull();
    }

    [HumansFact]
    public async Task ListStoreCheckoutSessions_NonEuroSession_RejectsList()
    {
        var svc = Answering(new StripeSettings { StoreKey = "rk_test_s" }, HttpStatusCode.OK, """
                                                                                              {"object":"list","url":"/v1/checkout/sessions","has_more":false,"data":[
                                                                                                {"id":"cs_eur","object":"checkout.session","currency":"eur","amount_total":1000,"created":1750000000},
                                                                                                {"id":"cs_usd","object":"checkout.session","currency":"usd","amount_total":1000,"created":1750000000}]}
                                                                                              """);

        var act = () => svc.ListStoreCheckoutSessionsAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*EUR*");
    }

    [HumansFact]
    public async Task ListStoreCheckoutSessions_StripeHoldsNone_ReturnsEmpty()
    {
        var svc = Answering(new StripeSettings { StoreKey = "rk_test_s" }, HttpStatusCode.OK,
            """{"object":"list","url":"/v1/checkout/sessions","has_more":false,"data":[]}""");

        (await svc.ListStoreCheckoutSessionsAsync()).Should().BeEmpty();
    }

    private static string SessionPayload(
        string eventType, Guid? orderId = null, string? metadataJson = null)
    {
        var metadata = metadataJson
            ?? "{\"humans_store_order_id\":\"" + (orderId ?? Guid.NewGuid()) + "\"}";

        return "{\"id\":\"evt_test_x\",\"object\":\"event\",\"type\":\"" + eventType + "\","
            + "\"data\":{\"object\":{"
            + "\"id\":\"cs_test_x\",\"object\":\"checkout.session\","
            + "\"payment_intent\":\"pi_test_x\",\"amount_total\":1999,\"currency\":\"eur\","
            + "\"payment_status\":\"paid\",\"created\":1750000000,"
            + "\"metadata\":" + metadata + "}}}";
    }

    /// <summary>
    /// Builds a real <c>Stripe-Signature</c> header the way Stripe does, so the parse path runs
    /// the SDK's genuine verification rather than a bypass. The tests that parse a signed event prove it right.
    /// </summary>
    private static string Sign(string payload, string secret)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{ts}.{payload}"));
        return $"t={ts},v1={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    [HumansFact]
    public async Task StoreRefunds_NoStoreAccount_ReturnNull()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        var requests = new List<StripeRequest>();
        http.MakeRequestAsync(Arg.Do<StripeRequest>(requests.Add), Arg.Any<CancellationToken>()).Returns(
            new StripeResponse(HttpStatusCode.OK, headers.Headers, """
                                                                   {"object":"list","has_more":false,"data":[
                                                                     {"id":"re_1","object":"refund","amount":12050,"currency":"eur","status":"succeeded","payment_intent":"pi_x","created":1756720800}]}
                                                                   """));
        var store = new StripeMirrorAccount { Name = "Store", Id = "acct_store", ApiKey = "rk_org" };
        var svc = new StripeService(Options.Create(new StripeSettings()), new CapturingLogger<StripeService>(), http,
            Options.Create(new StripeMirrorOptions { Accounts = [store] }));

        var refunds = await svc.ListStoreRefundsAsync("pi_x");

        refunds.Should().ContainSingle().Which.Should().Be(
            new StoreRefundData("re_1", "pi_x", 120.50m, "succeeded", NodaTime.Instant.FromUnixTimeSeconds(1756720800)));
        requests.Should().ContainSingle().Which.StripeHeaders["Stripe-Context"].Should().Be("acct_store");
        svc.StorePaymentDashboardUrl("pi_x").Should().Be("https://dashboard.stripe.com/acct_store/payments/pi_x");
        (await Build().Service.ListStoreRefundsAsync("pi_x")).Should().BeNull();
    }

    [HumansFact]
    public async Task StoreRefunds_NonEuroRefund_IsRejected()
    {
        var http = Substitute.For<IHttpClient>();
        using var headers = new HttpResponseMessage();
        http.MakeRequestAsync(Arg.Any<StripeRequest>(), Arg.Any<CancellationToken>()).Returns(
            new StripeResponse(HttpStatusCode.OK, headers.Headers, """
                                                                   {"object":"list","has_more":false,"data":[
                                                                     {"id":"re_1","object":"refund","amount":12050,"currency":"usd","status":"succeeded","payment_intent":"pi_x","created":1756720800}]}
                                                                   """));
        var store = new StripeMirrorAccount { Name = "Store", Id = "acct_store", ApiKey = "rk_org" };
        var svc = new StripeService(Options.Create(new StripeSettings()), new CapturingLogger<StripeService>(), http,
            Options.Create(new StripeMirrorOptions { Accounts = [store] }));

        await svc.Invoking(s => s.ListStoreRefundsAsync("pi_x")).Should().ThrowAsync<InvalidOperationException>();
    }
}
