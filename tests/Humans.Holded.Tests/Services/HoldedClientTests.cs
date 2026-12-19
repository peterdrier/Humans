using System.Net;
using System.Text;
using AwesomeAssertions;
using Humans.Holded.Contracts;
using Humans.Holded.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Text;
using NodaTime.Testing;

namespace Humans.Holded.Tests.Services;

public class HoldedClientTests
{
    private static HoldedClient Make(StubHandler handler) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.holded.com") },
            Options.Create(new HoldedClientOptions { ApiKey = "test-key" }),
            NullLogger<HoldedClient>.Instance,
            new HoldedCallLog(),
            new FakeClock(Instant.FromUtc(2026, 8, 10, 12, 0)), FixedOrgTimeZone.Madrid);

    [HumansTheory]
    [Xunit.InlineData("{malformed")]
    [Xunit.InlineData("{\"id\":42}")]
    [Xunit.InlineData("null", false)]
    [Xunit.InlineData("{}", false)]
    [Xunit.InlineData("{\"id\":null}", false)]
    [Xunit.InlineData("{\"id\":\"\"}", false)]
    [Xunit.InlineData("{\"id\":\"  \"}", false)]
    [Xunit.InlineData("{\"id\":\"account-1\"}", true, true)]
    public Task CreateExpenseAccount_UnreadableSuccess_IsNotRetried(
        string json, bool parseError = true, bool invalidCharset = false) =>
        CheckCreationResponseAsync(json, parseError, invalidCharset, client => client.CreateExpenseAccountAsync(62900000, "Otros servicios"));

    [HumansTheory]
    [Xunit.InlineData("{\"id\":\"doc-1\"}", true, true)]
    [Xunit.InlineData("{malformed")]
    [Xunit.InlineData("{\"id\":42}")]
    [Xunit.InlineData("null", false)]
    [Xunit.InlineData("{}", false)]
    [Xunit.InlineData("{\"id\":null}", false)]
    [Xunit.InlineData("{\"id\":\"\"}", false)]
    [Xunit.InlineData("{\"id\":\"  \"}", false)]
    public Task CreatePurchaseDocument_UnreadableSuccess_IsNotRetried(
        string json, bool parseError = true, bool invalidCharset = false) =>
        CheckCreationResponseAsync(json, parseError, invalidCharset, client => client.CreatePurchaseDocumentAsync(new()
        { ContactId = "contact-1", ContactName = "Alice", Date = Instant.FromUtc(2026, 5, 10, 0, 0), Lines = [] }));

    [HumansTheory]
    [Xunit.InlineData("{\"id\":\"contact-1\"}", true, true)]
    [Xunit.InlineData("{malformed")]
    [Xunit.InlineData("{\"id\":42}")]
    [Xunit.InlineData("null", false)]
    [Xunit.InlineData("{}", false)]
    [Xunit.InlineData("{\"id\":null}", false)]
    [Xunit.InlineData("{\"id\":\"\"}", false)]
    [Xunit.InlineData("{\"id\":\"  \"}", false)]
    public Task CreateContact_UnreadableSuccess_IsNotRetried(
        string json, bool parseError = true, bool invalidCharset = false) =>
        CheckCreationResponseAsync(json, parseError, invalidCharset, client => client.CreateContactAsync(new() { Name = "Alice" }));

    [HumansTheory]
    [Xunit.InlineData("{\"id\":\"invoice-1\"}", true, true)]
    [Xunit.InlineData("{malformed")]
    [Xunit.InlineData("{\"id\":42}")]
    [Xunit.InlineData("null", false)]
    [Xunit.InlineData("{}", false)]
    [Xunit.InlineData("{\"id\":null}", false)]
    [Xunit.InlineData("{\"id\":\"\"}", false)]
    [Xunit.InlineData("{\"id\":\"  \"}", false)]
    public Task CreateSalesDocument_UnreadableSuccess_IsNotRetried(
        string json, bool parseError = true, bool invalidCharset = false) =>
        CheckCreationResponseAsync(json, parseError, invalidCharset, client => client.CreateSalesDocumentAsync(HoldedSalesDocumentKind.Invoice,
            new() { ContactId = "contact-1", Date = Instant.FromUtc(2026, 5, 10, 0, 0), Lines = [] }));

    private static async Task CheckCreationResponseAsync(
        string json, bool parseError, bool invalidCharset, Func<HoldedClient, Task<string>> create)
    {
        var calls = 0;
        var client = Make(new StubHandler(_ =>
        {
            calls++;
            var response = Respond(HttpStatusCode.Created, json);
            if (invalidCharset) response.Content.Headers.ContentType!.CharSet = "unsupported-charset";
            return response;
        }));

        var act = () => create(client);
        var failure = await act.Should().ThrowAsync<HoldedPermanentException>();
        if (parseError) failure.Which.InnerException.Should().NotBeNull();
        calls.Should().Be(1);
    }

    [HumansFact]
    public async Task CreatePurchaseDocumentAsync_Posted_ReturnsId()
    {
        string? capturedBody = null;
        var handler = new StubHandler(req =>
        {
            req.Method.Method.Should().Be("POST");
            req.RequestUri!.PathAndQuery.Should().Be("/api/v2/purchases");
            req.Headers.Authorization!.Scheme.Should().Be("Bearer");
            req.Headers.Authorization!.Parameter.Should().Be("test-key");
            capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.Created, """{"id":"doc-123"}""");
        });

        var client = Make(handler);
        var id = await client.CreatePurchaseDocumentAsync(new HoldedPurchaseDocumentInput
        {
            ContactId = "contact-1",
            ContactName = "Alice",
            Date = Instant.FromUtc(2026, 5, 10, 0, 0),
            Notes = "Expense report abc-123",
            Lines = [new() { Description = "Train", Amount = 19.52m, AccountId = "acc-629001" }],
        });

        id.Should().Be("doc-123");
        capturedBody.Should().Contain("\"contact_id\":\"contact-1\"");
        capturedBody.Should().Contain("\"date\":\"2026-05-10\"");
        capturedBody.Should().Contain("\"account\":\"acc-629001\"");
        capturedBody.Should().Contain("\"notes\":\"Expense report abc-123\"");
        // Tags are dead on the write side — the mapped account books the doc
        // to the right category from creation, so no tags are sent at all.
        capturedBody.Should().NotContain("tags");
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_UnusedMetadata_IsNotParsed()
    {
        var json = """
        {
          "id":42,"document_number":{},
          "subtotal":"unreadable","tax":{},"total":[],
          "payments_total":"unreadable","payments_pending":{},
          "approved_at":"2026-05-10T09:00:00",
          "tags":42,
          "notes":"Published notes",
          "payments_detail":[
            {"id":"6ad492bfadfbf95ccf087fde","amount":"17.00","date":"2026-10-16","bank_id":"69d65af9b42dd1dd620d9330"},
            {"id":"6ad492bfadfbf95ccf087fdf","amount":"2.52","date":"2026-10-17","bank_id":null}
          ]
        }
        """;
        var handler = new StubHandler(req =>
        {
            req.Method.Method.Should().Be("GET");
            req.RequestUri!.PathAndQuery
                .Should().Be("/api/v2/purchases/doc-123");
            return Respond(HttpStatusCode.OK, json);
        });

        var client = Make(handler);
        var doc = await client.GetPurchaseDocumentAsync("doc-123");

        doc.ApprovedAt.Should().NotBeNull();
        doc.Notes.Should().Be("Published notes");
        // The live payments_detail shape (2026-10-18): a 2-dp amount string, a plain date, bank_id.
        doc.Payments.Should().HaveCount(2);
        doc.Payments[0].Should().Be(new HoldedPaymentDetailDto(
            "6ad492bfadfbf95ccf087fde", 17.00m, new LocalDate(2026, 10, 16), "69d65af9b42dd1dd620d9330"));
        doc.Payments[1].BankId.Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData("2026-05-10T09:00:00", "2026-05-10T07:00:00Z")] // offset-less: Madrid summer time
    [Xunit.InlineData("2026-12-08T00:00:00+01:00", "2026-12-07T23:00:00Z")]
    [Xunit.InlineData("2026-12-08T00:00:00Z", "2026-12-08T00:00:00Z")]
    [Xunit.InlineData("2026-12-08T00:00:00-05:00", "2026-12-08T05:00:00Z")]
    public async Task GetPurchaseDocumentAsync_IsoApprovedAt_ReadsInstant(string approvedAt, string expected)
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, $$"""{"approved_at":"{{approvedAt}}"}"""));

        var doc = await Make(handler).GetPurchaseDocumentAsync("doc-123");

        doc.ApprovedAt.Should().Be(InstantPattern.General.Parse(expected).Value);
    }

    [HumansTheory]
    [Xunit.InlineData("""{"approved_at":null}""")]
    [Xunit.InlineData("""{"approved_at":""}""")]
    [Xunit.InlineData("{}")]
    public async Task GetPurchaseDocumentAsync_NoApprovedAt_ReadsNull(string json)
    {
        var doc = await Make(new StubHandler(_ => Respond(HttpStatusCode.OK, json))).GetPurchaseDocumentAsync("doc-123");

        doc.ApprovedAt.Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData("yesterday")]
    [Xunit.InlineData("2026-12-08")]
    [Xunit.InlineData("2026-12-08T00:00:00+25:00")]
    public async Task GetPurchaseDocumentAsync_MalformedApprovedAt_IsPermanent(string approvedAt)
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, $$"""{"approved_at":"{{approvedAt}}"}"""));

        var act = async () => await Make(handler).GetPurchaseDocumentAsync("doc-123");

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_NoPaymentsDetail_ReadsAsNoPayments()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, """{"id":"doc-123","total":"5.00"}"""));

        var doc = await Make(handler).GetPurchaseDocumentAsync("doc-123");

        doc.Payments.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_MalformedPaymentEntry_IsDropped()
    {
        // One GUI-entered payment in an unexpected shape must not fail every reader of the document
        // (the publisher, the paid poll, the before-read of a payment mid-allocation).
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, """
            {"id":"doc-123","total":"5.00","payments_detail":[
              {"id":"pay-bad-date","amount":"5.00","date":"yesterday","bank_id":"b1"},
              {"id":"pay-bad-amount","amount":{"x":1},"date":"2026-10-16","bank_id":"b1"},
              {"id":42,"amount":"5.00","date":"2026-10-16"},
              {"id":"pay-ok","amount":"5.00","date":"2026-10-16","bank_id":"b1"}]}
            """));

        var doc = await Make(handler).GetPurchaseDocumentAsync("doc-123");

        doc.Payments.Select(p => p.Id).Should().Equal("pay-ok");
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_UnreadableBody_IsPermanent()
    {
        // Callers handle only IHoldedClient's two typed exceptions; a raw parse throw from a bad
        // stored value would escape the client and leak an Infrastructure detail upward.
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, """{"notes":42}"""));
        var client = Make(handler);

        var act = async () => await client.GetPurchaseDocumentAsync("doc-123");

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_404Throws_HoldedPermanent()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.NotFound, "{}"));
        var client = Make(handler);

        var act = async () => await client.GetPurchaseDocumentAsync("missing");

        var ex = await act.Should().ThrowAsync<HoldedPermanentException>();
        ex.Which.StatusCode.Should().Be(404);
    }

    [HumansFact]
    public async Task ApprovePurchaseDocumentAsync_AlreadyApproved_ReturnsNormally()
    {
        // Holded's production reply to re-approving a doc a retried push already approved.
        var handler = new StubHandler(_ => Respond(HttpStatusCode.BadRequest,
            """{"type":"https:\/\/api.holded.com\/problems\/bad-request","title":"Bad request","status":400,"detail":"Document already approved"}"""));
        var client = Make(handler);

        var act = async () => await client.ApprovePurchaseDocumentAsync("doc-123");

        await act.Should().NotThrowAsync();
    }

    [HumansFact]
    public async Task ApprovePurchaseDocumentAsync_OtherBadRequest_StillThrows()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.BadRequest,
            """{"status":400,"detail":"Document has no lines"}"""));
        var client = Make(handler);

        var act = async () => await client.ApprovePurchaseDocumentAsync("doc-123");

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansTheory]
    [Xunit.InlineData(HoldedSalesDocumentKind.Invoice, "/api/v2/invoices/doc-123/approve")]
    [Xunit.InlineData(HoldedSalesDocumentKind.SalesReceipt, "/api/v2/sales-receipts/doc-123/approve")]
    public async Task ApproveSalesDocumentAsync_SendsEmptyContentWithZeroContentLength(
        HoldedSalesDocumentKind kind, string path)
    {
        HttpMethod? method = null;
        string? seenPath = null;
        long? contentLength = null;
        var client = Make(new StubHandler(req =>
        {
            method = req.Method;
            seenPath = req.RequestUri!.AbsolutePath;
            contentLength = req.Content?.Headers.ContentLength;
            return Respond(HttpStatusCode.OK, "{}");
        }));

        await client.ApproveSalesDocumentAsync(kind, "doc-123");

        method.Should().Be(HttpMethod.Post);
        seenPath.Should().Be(path);
        contentLength.Should().Be(0);
    }

    [HumansFact]
    public async Task ApproveSalesDocumentAsync_AlreadyApproved_ReturnsNormally()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.BadRequest,
            """{"type":"https:\/\/api.holded.com\/problems\/bad-request","title":"Bad request","status":400,"detail":"Document already approved"}"""));
        var client = Make(handler);

        var act = async () => await client.ApproveSalesDocumentAsync(
            HoldedSalesDocumentKind.Invoice, "doc-123");

        await act.Should().NotThrowAsync();
    }

    [HumansFact]
    public async Task ApproveSalesDocumentAsync_OtherBadRequest_StillThrows()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.BadRequest,
            """{"status":400,"detail":"Document has no lines"}"""));
        var client = Make(handler);

        var act = async () => await client.ApproveSalesDocumentAsync(
            HoldedSalesDocumentKind.Invoice, "doc-123");

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task DeletePurchaseDocumentAsync_Call_SendsDeleteToPurchaseUrl()
    {
        HttpRequestMessage? seen = null;
        var client = Make(new StubHandler(req => { seen = req; return new HttpResponseMessage(HttpStatusCode.NoContent); }));

        await client.DeletePurchaseDocumentAsync("doc-123");

        seen!.Method.Should().Be(HttpMethod.Delete);
        seen.RequestUri!.PathAndQuery.Should().Be("/api/v2/purchases/doc-123");
    }

    [HumansFact]
    public async Task DeletePurchaseDocumentAsync_ClientError_IsPermanent()
    {
        // A paid document cannot be deleted; the caller must list it for a human, never retry.
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.BadRequest, """{"status":400,"detail":"Document has payments"}""")));

        var act = async () => await client.DeletePurchaseDocumentAsync("doc-123");

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task PermanentFailure_IbanInResponseBody_IsMasked(bool escaped)
    {
        // The message becomes the outbox LastError, the audit description and the finance-admin
        // card. A 4xx on a contact create can echo the IBAN we just sent
        // (memory/code/iban-mask-in-logs.md). ResponseBody keeps the untouched body.
        var body = escaped
            ? System.Text.Json.JsonSerializer.Serialize(new { status = 0, info = "invalid iban E S 9 1 2100\u00a00418\n4502 0005 1332" })
            : """{"status":0,"info":"invalid iban ES9121000418450200051332"}""";
        var handler = new StubHandler(_ => Respond(HttpStatusCode.BadRequest, body));
        var client = Make(handler);

        var act = async () => await client.GetPurchaseDocumentAsync("doc-1");

        var ex = await act.Should().ThrowAsync<HoldedPermanentException>();
        ex.Which.Message.Should().NotContain("ES9121000418450200051332");
        ex.Which.Message.Should().Contain("ES91****332");
        ex.Which.Message.Should().NotContain("2100");
        ex.Which.ResponseBody.Should().Be(body);
    }

    [HumansFact]
    public async Task PermanentFailure_KeepsNonAsciiDiagnosticTextReadable()
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new { status = 0, info = "Proveedor inválido" });
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.BadRequest, body)));

        var act = async () => await client.GetPurchaseDocumentAsync("doc-1");

        var ex = await act.Should().ThrowAsync<HoldedPermanentException>();
        ex.Which.Message.Should().Contain("Proveedor inválido");
    }

    [HumansFact]
    public async Task GetPurchaseDocumentAsync_500Throws_HoldedTransient()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.ServiceUnavailable, ""));
        var client = Make(handler);

        var act = async () => await client.GetPurchaseDocumentAsync("doc-123");

        await act.Should().ThrowAsync<HoldedTransientException>();
    }

    /// <summary>Routes a payment round-trip: the document is read before and after the POST, and the
    /// POST itself answers <c>{"status":"paid"}</c> and nothing else — the live shape (2026-10-18).
    /// <paramref name="afterDetail"/> is what the second read's <c>payments_detail</c> holds.</summary>
    private static StubHandler PaymentHandler(
        string beforeDetail, string afterDetail, Action<HttpRequestMessage>? onPost = null,
        Func<int, HttpResponseMessage?>? overrideGet = null, HttpStatusCode postStatus = HttpStatusCode.Created)
    {
        var gets = 0;
        return new StubHandler(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                req.RequestUri!.PathAndQuery.Should().Be("/api/v2/purchases/doc-123/payments");
                onPost?.Invoke(req);
                return Respond(postStatus, """{"status":"paid"}""");
            }
            req.RequestUri!.PathAndQuery.Should().Be("/api/v2/purchases/doc-123");
            gets++;
            if (overrideGet?.Invoke(gets) is { } forced) return forced;
            var detail = gets == 1 ? beforeDetail : afterDetail;
            return Respond(HttpStatusCode.OK, $$"""{"id":"doc-123","total":"50.00","payments_detail":[{{detail}}]}""");
        });
    }

    private const string OldPayment =
        """{"id":"pay-old","amount":"18.00","date":"2026-08-25","bank_id":"treasury-1"}""";
    private const string NewPayment =
        """{"id":"pay-9","amount":"18.00","date":"2026-08-25","bank_id":"treasury-1"}""";

    [HumansFact]
    public async Task PayPurchaseDocumentAsync_Amount_IsPostedAsString()
    {
        // The POST response carries no id — never did. The id is the payments_detail entry that is
        // new after the POST and matches the amount, date and treasury account just sent, even when
        // an identical earlier payment sits on the document.
        string? capturedBody = null;
        var handler = PaymentHandler(
            OldPayment, OldPayment + "," + NewPayment,
            onPost: req => capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd());

        var id = await Make(handler).PayPurchaseDocumentAsync(
            "doc-123", 18m, "treasury-1", new LocalDate(2026, 8, 25), "SEPA payout E1");

        id.Should().Be("pay-9");
        // v2 rejects a JSON number here — the amount has to go over the wire as a decimal string.
        capturedBody.Should().Contain("\"amount\":\"18.00\"");
        capturedBody.Should().Contain("\"treasury_id\":\"treasury-1\"");
        capturedBody.Should().Contain("\"date\":\"2026-08-25\"");
    }

    [HumansFact]
    public async Task PayPurchaseDocumentAsync_NoTreasuryAccount_OmitsKey()
    {
        // A null treasury_id is not "use the default" to Holded — the key is simply left out, and
        // the after-read then matches on amount and date alone, whatever bank Holded picked.
        string? capturedBody = null;
        var handler = PaymentHandler(
            "", """{"id":"pay-9","amount":"5.00","date":"2026-08-25","bank_id":"whatever"}""",
            onPost: req => capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd());

        var id = await Make(handler).PayPurchaseDocumentAsync(
            "doc-123", 5m, "", new LocalDate(2026, 8, 25), null);

        id.Should().Be("pay-9");
        capturedBody.Should().NotContain("treasury_id");
        capturedBody.Should().NotContain("description");
    }

    [HumansTheory]
    [Xunit.InlineData("")]                                          // nothing new on the document
    [Xunit.InlineData("""{"id":"pay-9","amount":"18.01","date":"2026-08-25","bank_id":"treasury-1"}""")]
    [Xunit.InlineData("""{"id":"pay-9","amount":"18.00","date":"2026-08-24","bank_id":"treasury-1"}""")]
    [Xunit.InlineData("""{"id":"pay-9","amount":"18.00","date":"2026-08-25","bank_id":"treasury-2"}""")]
    [Xunit.InlineData("""{"id":"pay-9","amount":"18.00","date":"2026-08-25","bank_id":"treasury-1"},{"id":"pay-10","amount":"18.00","date":"2026-08-25","bank_id":"treasury-1"}""")]
    public async Task PayPurchaseDocumentAsync_NoSingleNewPayment_IsUnconfirmed(string afterDetail)
    {
        // A 2xx means the payment posted. Throwing would lose it from the record and let the caller
        // pay again — the sentinel keeps it, naming the document a human has to check in Holded.
        // Zero new matching entries and two of them are both "cannot tell which": the sentinel.
        var handler = PaymentHandler(OldPayment, OldPayment + (afterDetail.Length == 0 ? "" : "," + afterDetail));

        var id = await Make(handler).PayPurchaseDocumentAsync(
            "doc-123", 18m, "treasury-1", new LocalDate(2026, 8, 25), null);

        id.Should().Be("unconfirmed:doc-123");
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task PayPurchaseDocumentAsync_PostAnswers503_ChecksDocument(bool savedAnyway)
    {
        // Production, 2026-11-05: a 503 is not proof nothing was saved. The document decides.
        var handler = PaymentHandler(
            OldPayment, OldPayment + (savedAnyway ? "," + NewPayment : ""),
            postStatus: HttpStatusCode.ServiceUnavailable);

        var act = async () => await Make(handler).PayPurchaseDocumentAsync(
            "doc-123", 18m, "treasury-1", new LocalDate(2026, 8, 25), null);

        if (savedAnyway) (await act()).Should().Be("pay-9");
        else await act.Should().ThrowAsync<HoldedTransientException>();
    }

    [HumansFact]
    public async Task PayPurchaseDocumentAsync_ReadFailsBeforePost_PostsNothing()
    {
        // Without the before-list the new payment could not be told apart afterwards, so the read
        // failing is a refusal: nothing is posted, and the caller handles it like any refused call.
        var posts = 0;
        var handler = PaymentHandler(
            "", "", onPost: _ => posts++,
            overrideGet: n => n == 1 ? Respond(HttpStatusCode.ServiceUnavailable, "") : null);

        var act = async () => await Make(handler).PayPurchaseDocumentAsync(
            "doc-123", 5m, "treasury-1", new LocalDate(2026, 8, 25), null);

        await act.Should().ThrowAsync<HoldedTransientException>();
        posts.Should().Be(0);
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task AcceptedFinancialPosting_UnreadableResponse_ReturnsAnUnconfirmedRef(bool ledgerEntry, bool invalidCharset)
    {
        // For a ledger entry the unreadable body is the POST's own; for a payment it is the
        // document re-read after the POST. Either way the money is posted and the ref is a sentinel.
        var posts = 0;
        HttpResponseMessage Unreadable()
        {
            var response = Respond(HttpStatusCode.OK, invalidCharset ? "{\"id\":\"posted-1\"}" : "not json");
            if (invalidCharset) response.Content.Headers.ContentType!.CharSet = "unsupported-charset";
            return response;
        }
        var handler = ledgerEntry
            ? new StubHandler(_ => { posts++; return Unreadable(); })
            : PaymentHandler("", "", onPost: _ => posts++, overrideGet: n => n == 2 ? Unreadable() : null);
        var client = Make(handler);
        var date = new LocalDate(2026, 8, 25);

        var id = ledgerEntry
            ? await client.PostLedgerEntryAsync(date, 40000004, 57200001, 5m, "SEPA payout")
            : await client.PayPurchaseDocumentAsync("doc-123", 5m, "treasury-1", date, null);

        id.Should().Be(ledgerEntry ? "unconfirmed:entry" : "unconfirmed:doc-123");
        posts.Should().Be(1);
    }

    [HumansFact]
    public async Task PostLedgerEntryAsync_BalancedLines_ReturnsEntryId()
    {
        string? capturedBody = null;
        var handler = new StubHandler(req =>
        {
            req.Method.Method.Should().Be("POST");
            req.RequestUri!.PathAndQuery.Should().Be("/api/v2/ledger-entries");
            capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.Created, """{"id":"entry-7"}""");
        });

        var id = await Make(handler).PostLedgerEntryAsync(
            new LocalDate(2026, 9, 18), 40000004, 57200001, 20m, "SEPA payout E1");

        id.Should().Be("entry-7");
        capturedBody.Should().Contain("\"date\":\"2026-09-18\"");
        capturedBody.Should().Contain("\"notes\":\"SEPA payout E1\"");
        // Accounts go as ledger numbers, amounts as decimal strings — the shape v2 accepts.
        capturedBody.Should().Contain("\"account\":40000004").And.Contain("\"debit\":\"20.00\",\"credit\":\"0.00\"");
        capturedBody.Should().Contain("\"account\":57200001").And.Contain("\"debit\":\"0.00\",\"credit\":\"20.00\"");
    }

    [HumansFact]
    public async Task PostLedgerEntryAsync_ResponseWithoutId_IsUnconfirmed()
    {
        // A 2xx means the entry posted; throwing would let the caller post it twice.
        var handler = new StubHandler(_ => Respond(HttpStatusCode.Created, "{}"));

        var id = await Make(handler).PostLedgerEntryAsync(
            new LocalDate(2026, 9, 18), 40000004, 57200001, 20m, "SEPA payout E1");

        id.Should().Be("unconfirmed:entry");
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
