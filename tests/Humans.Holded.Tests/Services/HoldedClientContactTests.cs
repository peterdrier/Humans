using System.Net;
using System.Text;
using AwesomeAssertions;
using Humans.Holded.Contracts;
using Humans.Holded.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;

namespace Humans.Holded.Tests.Services;

public class HoldedClientContactTests
{
    private static HoldedClient Make(StubHandler handler, ILogger<HoldedClient>? logger = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.holded.com") },
            Options.Create(new HoldedClientOptions { ApiKey = "test-key" }),
            logger ?? NullLogger<HoldedClient>.Instance,
            new HoldedCallLog(),
            new FakeClock(Instant.FromUtc(2026, 8, 10, 12, 0)), FixedOrgTimeZone.Madrid);

    private static HoldedClient MakeContactList(string contact) =>
        Make(new StubHandler(_ => Respond(HttpStatusCode.OK,
            "{\"items\":[" + contact + "],\"cursor\":null,\"has_more\":false}")));

    [HumansFact]
    public async Task ListContacts_SupplierRecord_ParsesNumber()
    {
        var json = """{"id":"c1","name":"Daniela Real","supplier_record":{"num":40000001.0}}""";
        var client = MakeContactList(json);

        var contact = (await client.ListContactsAsync()).Single();

        contact.Id.Should().Be("c1");
        contact.SupplierAccountNum.Should().Be(40000001);
    }

    [HumansFact]
    public async Task ListContacts_FractionalAccountNumber_IsRefused()
    {
        var client = MakeContactList("""{"id":"c1","name":"Daniela Real","supplier_record":{"num":40000001.5}}""");

        var act = async () => (await client.ListContactsAsync()).Single();

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansTheory]
    [Xunit.InlineData("{\"id\":\"c1\",\"name\":\"X\"}")]
    public async Task ListContacts_NoSupplierAccountNumber_IsNull(string json)
    {
        var client = MakeContactList(json);
        var contact = (await client.ListContactsAsync()).Single();
        contact.Id.Should().Be("c1");
        contact.SupplierAccountNum.Should().BeNull();
    }

    [HumansTheory]
    [Xunit.InlineData("{\"id\":\"\"}")]
    [Xunit.InlineData("{\"id\":\"   \"}")]
    public async Task ListContacts_BlankIdentity_IsRefused(string json)
    {
        var client = MakeContactList(json);

        var act = async () => (await client.ListContactsAsync()).Single();

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task ListContacts_BillAddress_IsJoined()
    {
        var json = """
        {
          "id":"c1","name":"Daniela Real","trade_name":"Dani",
          "email":"dani@example.org","phone":"911111111","mobile":"600000000",
          "iban":"ES1234567890","code":"12345678A",
          "bill_address":{"address":"Calle Mayor 1","city":"Madrid","postal_code":"28001",
            "province":"Madrid","country":"Spain","country_code":"ES","info":null}
        }
        """;
        var client = MakeContactList(json);

        var contact = (await client.ListContactsAsync()).Single();

        contact.TradeName.Should().Be("Dani");
        contact.Email.Should().Be("dani@example.org");
        contact.Phone.Should().Be("911111111");
        contact.Mobile.Should().Be("600000000");
        contact.Iban.Should().Be("ES1234567890");
        contact.TaxCode.Should().Be("12345678A");
        contact.Address.Should().Be("Calle Mayor 1, 28001, Madrid, Madrid, Spain");
    }

    [HumansFact]
    public async Task ListContacts_NoBillAddress_InfoFieldsNull()
    {
        var client = MakeContactList("""{"id":"c1","name":"X"}""");

        var contact = (await client.ListContactsAsync()).Single();

        contact.TradeName.Should().BeNull();
        contact.Address.Should().BeNull();
    }

    [HumansFact]
    public async Task ListContacts_Contact_ParsesSupplierAccountNumber()
    {
        var json = """
        {"items":[
          {"id":"c1","name":"Daniela Real","supplier_record":{"num":40000001}},
          {"id":"c2","name":"Acme Supplies SL"}
        ],"cursor":null,"has_more":false}
        """;
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.OK, json)));

        var contacts = await client.ListContactsAsync();

        contacts.Should().HaveCount(2);
        contacts[0].Id.Should().Be("c1");
        contacts[0].SupplierAccountNum.Should().Be(40000001);
        contacts[1].Id.Should().Be("c2");
        contacts[1].SupplierAccountNum.Should().BeNull();
    }

    [HumansFact]
    public async Task ListContacts_NonObjectSupplierRecord_HasNoAccount()
    {
        // Holded represents an absent supplier sub-record as []; this is a valid contact,
        // so it must remain in the complete list rather than fail the pull.
        var json = """
        {"items":[
          {"id":"c1","name":"Client Only SL","supplier_record":[]},
          {"id":"c2","name":"Daniela Real","supplier_record":{"num":40000001}}
        ],"cursor":null,"has_more":false}
        """;
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.OK, json)));

        var contacts = await client.ListContactsAsync();

        contacts.Should().HaveCount(2);
        contacts[0].Name.Should().Be("Client Only SL");
        contacts[0].SupplierAccountNum.Should().BeNull();
        contacts[1].SupplierAccountNum.Should().Be(40000001);
    }

    [HumansFact]
    public async Task ListContacts_UnreadablePageEnvelope_IsPermanent()
    {
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.OK, "not json")));

        var act = async () => await client.ListContactsAsync();

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansTheory]
    [Xunit.InlineData("{\"id\":42}")]
    [Xunit.InlineData("{}")]
    [Xunit.InlineData("{\"id\":null}")]
    [Xunit.InlineData("{\"id\":\"\"}")]
    [Xunit.InlineData("{\"id\":\"   \"}")]
    [Xunit.InlineData("""{"id":"bad","name":42}""")]
    [Xunit.InlineData("""{"id":"bad","supplier_record":{"num":40000001.5}}""")]
    public async Task ListContacts_UnreadableContact_RefusesWholeList(string unreadable)
    {
        var json = $$$"""
        {"items":[
          {{{unreadable}}},
          {"id":"c2","name":"Daniela Real","supplier_record":{"num":40000001}}
        ],"cursor":null,"has_more":false}
        """;
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.OK, json)));

        var action = () => client.ListContactsAsync();

        await action.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task ListContacts_UnreadableContact_IsPermanent()
    {
        var client = MakeContactList("""{"id":42,"name":"Numeric id"}""");

        var act = async () => (await client.ListContactsAsync()).Single();

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task ListContacts_HasMore_FollowsCursor()
    {
        // An unpaged call silently truncates at whatever cap Holded applies.
        var callCount = 0;
        string? secondQuery = null;
        var handler = new StubHandler(req =>
        {
            callCount++;
            if (callCount == 1)
            {
                return Respond(HttpStatusCode.OK,
                    """{"items":[{"id":"c1","name":"A"}],"cursor":"c1","has_more":true}""");
            }
            secondQuery = req.RequestUri!.Query;
            return Respond(HttpStatusCode.OK,
                """{"items":[{"id":"c2","name":"B"}],"cursor":null,"has_more":false}""");
        });
        var client = Make(handler);

        var contacts = await client.ListContactsAsync();

        contacts.Select(c => c.Id).Should().Equal("c1", "c2");
        callCount.Should().Be(2);
        secondQuery.Should().Contain("cursor=c1");
    }

    [HumansFact]
    public async Task ListContacts_NoMorePages_MakesOneCall()
    {
        var callCount = 0;
        var handler = new StubHandler(_ =>
        {
            callCount++;
            return Respond(HttpStatusCode.OK, """{"items":[],"cursor":null,"has_more":false}""");
        });
        var client = Make(handler);

        var contacts = await client.ListContactsAsync();

        contacts.Should().BeEmpty();
        callCount.Should().Be(1);
    }

    [HumansFact]
    public async Task CreateContact_Posted_ReturnsId()
    {
        string? method = null;
        var client = Make(new StubHandler(req =>
        {
            method = req.Method.Method;
            return Respond(HttpStatusCode.OK, """{"id":"new-c"}""");
        }));

        var id = await client.CreateContactAsync(new HoldedContactInput { Name = "Legal" });

        method.Should().Be("POST");
        id.Should().Be("new-c");
    }

    [HumansFact]
    public async Task CreateContact_Body_HasNoCustomId()
    {
        // v2 contacts POST schema has no `custom_id` property (it is read-only on GET).
        string? capturedBody = null;
        var client = Make(new StubHandler(req =>
        {
            capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.OK, """{"id":"new-c"}""");
        }));

        await client.CreateContactAsync(
            new HoldedContactInput { Name = "Legal" });

        capturedBody.Should().NotContain("custom_id");
        capturedBody.Should().NotContain("customId");
    }

    [HumansFact]
    public async Task CreateContact_Body_HasCreditorType()
    {
        string? capturedBody = null;
        var client = Make(new StubHandler(req =>
        {
            capturedBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.OK, """{"id":"new-c"}""");
        }));

        await client.CreateContactAsync(
            new HoldedContactInput { Name = "Legal" });

        capturedBody.Should().Contain("\"type\":\"creditor\"");
    }

    [HumansTheory]
    [Xunit.InlineData("{}")]
    [Xunit.InlineData("{\"id\":null}")]
    [Xunit.InlineData("{\"id\":\"\"}")]
    [Xunit.InlineData("{\"id\":\"  \"}")]
    public async Task CreateContact_ResponseWithoutId_IsPermanent(string response)
    {
        var client = Make(new StubHandler(_ => Respond(HttpStatusCode.OK, response)));

        var act = () => client.CreateContactAsync(
            new HoldedContactInput { Name = "Legal" });

        await act.Should().ThrowAsync<HoldedPermanentException>();
    }

    [HumansFact]
    public async Task CreateContactAsync_Client_SendsTaxCodeWithAddress()
    {
        string? body = null;
        var handler = new StubHandler(req =>
        {
            body = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.Created, """{"id":"contact-1"}""");
        });

        await Make(handler).CreateContactAsync(new HoldedContactInput
        {
            Name = "Camp Frio SL",
            Type = "client",
            TaxCode = "B12345678",
            Address = "Calle Falsa 1",
            CountryCode = "ES",
            Email = "lead@campfrio.example",
        });

        body.Should().Contain("\"type\":\"client\"");
        body.Should().Contain("\"code\":\"B12345678\"");
        body.Should().Contain("\"country_code\":\"ES\"");
        body.Should().Contain("\"address\":\"Calle Falsa 1\"");
    }

    [HumansFact]
    public async Task CreateContactAsync_OmitsEveryFieldItHoldsNoValueFor()
    {
        // A key sent with a null value is a value to Holded; a field the caller does not hold is
        // left off the body entirely rather than sent as null.
        string? body = null;
        var handler = new StubHandler(req =>
        {
            body = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.OK, """{"id":"contact-1"}""");
        });

        await Make(handler).CreateContactAsync(
            new HoldedContactInput
            {
                Name = "Supplier",
                Type = "creditor",
                Iban = "ES9121000418450200051332",
            });

        body.Should().NotContain("code");
        body.Should().NotContain("email");
        body.Should().NotContain("bill_address");
        body.Should().NotContain("trade_name");
        body.Should().NotContain("null");
        // What it does mean to send still goes.
        body.Should().Contain("\"name\":\"Supplier\"");
        body.Should().Contain("\"iban\":\"ES9121000418450200051332\"");
    }

    [HumansFact]
    public async Task CreateContactAsync_StillSendsTheFieldsItDoesHold()
    {
        // Omission must not swallow a value a caller deliberately supplied.
        string? body = null;
        var handler = new StubHandler(req =>
        {
            body = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.Created, """{"id":"contact-1"}""");
        });

        await Make(handler).CreateContactAsync(new HoldedContactInput
        {
            Name = "Camp Frio SL",
            TradeName = "Camp Frio",
            Type = "client",
            TaxCode = "B12345678",
            Email = "lead@campfrio.example",
            Address = "Calle Falsa 1",
            CountryCode = "ES",
        });

        body.Should().Contain("\"trade_name\":\"Camp Frio\"");
        body.Should().Contain("\"code\":\"B12345678\"");
        body.Should().Contain("\"email\":\"lead@campfrio.example\"");
        body.Should().Contain("\"address\":\"Calle Falsa 1\"");
        body.Should().Contain("\"country_code\":\"ES\"");
    }

    [HumansFact]
    public async Task DeleteContactAsync_SendsDeleteToTheContactPath()
    {
        HttpRequestMessage? seen = null;
        var handler = new StubHandler(req =>
        {
            seen = req;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        await Make(handler).DeleteContactAsync("contact-1");

        seen!.Method.Should().Be(HttpMethod.Delete);
        seen.RequestUri!.AbsolutePath.Should().Be("/api/v2/contacts/contact-1");
    }

    [HumansFact]
    public async Task DeleteContactAsync_AlreadyGone_IsSuccess()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.NotFound, """{"error":"not found"}"""));

        var act = () => Make(handler).DeleteContactAsync("gone");

        await act.Should().NotThrowAsync();
    }

    // v2's contact PUT is a full replacement, so the update sends the whole contact as read.
    private const string FullContact = """
        {"id":"c1","name":"Ana Old","trade_name":"Dani","type":"creditor","code":"12345678A",
         "email":"ana@example.org","iban":"DE89370400440532013000","tags":["member"],
         "customFields":[{"field":"x","value":"y"}],"unknown_future_field":{"nested":[1,2]},
         "supplier_record":{"num":40000004,"name":"Ana Old"},"client_record":[]}
        """;

    /// <summary>Answers the GET with <paramref name="contact"/> and records the PUT's body.</summary>
    private static (HoldedClient Client, List<HttpMethod> Methods, Func<string?> PutBody) MakeUpdate(
        string contact, HttpStatusCode getStatus = HttpStatusCode.OK)
    {
        var methods = new List<HttpMethod>();
        string? putBody = null;
        var client = Make(new StubHandler(req =>
        {
            methods.Add(req.Method);
            if (req.Method == HttpMethod.Get) return Respond(getStatus, contact);
            putBody = new StreamReader(req.Content!.ReadAsStream()).ReadToEnd();
            return Respond(HttpStatusCode.OK, """{"status":1}""");
        }));
        return (client, methods, () => putBody);
    }

    [HumansFact]
    public async Task UpdateContactIdentity_Put_KeepsEveryOtherFieldVerbatim()
    {
        var (client, _, putBody) = MakeUpdate(FullContact);

        await client.UpdateContactIdentityAsync("c1", 40000004, "Ana García", "ES9121000418450200051332");

        var expected = System.Text.Json.Nodes.JsonNode.Parse(FullContact)!.AsObject();
        expected["name"] = "Ana García";
        expected["iban"] = "ES9121000418450200051332";
        expected["supplier_record"] = 40000004;
        expected["client_record"] = null;
        System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(putBody()!), expected)
            .Should().BeTrue(putBody());
    }

    [HumansTheory]
    [Xunit.InlineData("[]", null)]
    [Xunit.InlineData("null", null)]
    [Xunit.InlineData("{\"num\":43000007,\"name\":\"Client account\"}", 43000007)]
    public async Task UpdateContactIdentity_AccountObjects_SendsAccountNumbers(string clientRecord, int? clientAccount)
    {
        var (client, methods, putBody) = MakeUpdate(FullContact.Replace("\"client_record\":[]", "\"client_record\":" + clientRecord, StringComparison.Ordinal));

        await client.UpdateContactIdentityAsync("c1", 40000004, null, "ES9121000418450200051332");

        methods.Should().Equal(HttpMethod.Get, HttpMethod.Put);
        var sent = System.Text.Json.Nodes.JsonNode.Parse(putBody()!)!;
        sent["supplier_record"]!.GetValue<int>().Should().Be(40000004);
        ((int?)sent["client_record"]).Should().Be(clientAccount);
        sent["name"]!.GetValue<string>().Should().Be("Ana Old");
    }

    [HumansFact]
    public async Task UpdateContactIdentity_PutRejected_LogsAccountRecords()
    {
        var logger = new CapturingLogger<HoldedClient>();
        var client = Make(new StubHandler(req => req.Method == HttpMethod.Get
            ? Respond(HttpStatusCode.OK, FullContact)
            : Respond(HttpStatusCode.BadRequest, "Invalid supplier_record")), logger);

        var act = () => client.UpdateContactIdentityAsync("c1", 40000004, "Ana García", null);

        await act.Should().ThrowAsync<HoldedPermanentException>();
        var entry = logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("identity update rejected", StringComparison.Ordinal)).Subject;
        entry.Message.Should().Contain("c1").And.Contain("Invalid supplier_record")
            .And.Contain("GET supplier_record: {\"num\":40000004,\"name\":\"Ana Old\"}; client_record: []");
        entry.Message.Should().NotContain("ana@example.org").And.NotContain("DE89370400440532013000");
    }

    [HumansTheory]
    [Xunit.InlineData("""{"id":"c1","name":"Ana"}""")]
    [Xunit.InlineData("""{"id":"c1","name":"Ana","supplier_record":[]}""")]
    [Xunit.InlineData("""{"id":"c1","name":"Ana","supplier_record":{"num":40000060}}""")]
    [Xunit.InlineData("""{"id":"c1","name":"Ana","supplier_record":{"num":40000004.5}}""")]
    [Xunit.InlineData("not json")]
    [Xunit.InlineData("[]")]
    public async Task UpdateContactIdentity_UnexpectedContact_WritesNothing(string contact)
    {
        var (client, methods, _) = MakeUpdate(contact);

        var act = () => client.UpdateContactIdentityAsync("c1", 40000004, "Ana García", null);

        await act.Should().ThrowAsync<HoldedPermanentException>();
        methods.Should().Equal(HttpMethod.Get);
    }

    [HumansFact]
    public async Task UpdateContactIdentity_ContactGone_WritesNothing()
    {
        var (client, methods, _) = MakeUpdate("""{"error":"not found"}""", HttpStatusCode.NotFound);

        var act = () => client.UpdateContactIdentityAsync("c1", 40000004, "Ana García", null);

        await act.Should().ThrowAsync<HoldedApiException>();
        methods.Should().Equal(HttpMethod.Get);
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
