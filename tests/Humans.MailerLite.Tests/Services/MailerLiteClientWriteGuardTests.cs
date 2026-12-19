using System.Net;
using AwesomeAssertions;
using Humans.MailerLite.Services.MailerLite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Humans.MailerLite.Tests.Services;

public class MailerLiteClientWriteGuardTests
{
    [HumansTheory]
    [Xunit.InlineData("{}")]
    [Xunit.InlineData("{\"data\":null}")]
    [Xunit.InlineData("""{"data":{"name":"Humans - Test"}}""")]
    [Xunit.InlineData("""{"data":{"id":"  ","name":"Humans - Test"}}""")]
    [Xunit.InlineData("""{"data":{"id":"42"}}""")]
    [Xunit.InlineData("""{"data":{"id":"42","name":"  "}}""")]
    [Xunit.InlineData("""{"data":{"id":"42","name":"Humans - Other"}}""")]
    public async Task CreateGroupAsync_RejectsInvalidGroupWithoutPoisoningTheSnapshot(string response)
    {
        var handler = new ScriptedHandler();
        handler.EnqueueJson(HttpStatusCode.OK, """{"data":[],"meta":{"next_cursor":null}}""");
        handler.EnqueueJson(HttpStatusCode.OK, """{"data":[],"meta":{"current_page":1,"last_page":1}}""");
        handler.EnqueueJson(HttpStatusCode.OK, response);
        handler.EnqueueJson(HttpStatusCode.OK,
            """{"data":{"id":"42","name":"Humans - Test","created_at":"2026-01-01 00:00:00","active_count":0,"unsubscribed_count":0,"unconfirmed_count":0,"bounced_count":0,"junk_count":0}}""");
        var client = NewClient(handler);
        await client.ListGroupsAsync();

        var create = async () => await client.CreateGroupAsync("Humans - Test");
        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*CreateGroup*");
        (await client.ListGroupsAsync()).Should().BeEmpty();

        var group = await client.CreateGroupAsync("Humans - Test");
        group.Id.Should().Be("42");
        (await client.ListGroupsAsync()).Should().ContainSingle().Which.Should().Be(group);
    }

    [HumansFact]
    public async Task CreateGroupAsync_RejectsNonHumansName()
    {
        var client = NewClient(new ScriptedHandler());

        var act = async () => await client.CreateGroupAsync("Newsletter");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Humans - *");
    }

    [HumansFact]
    public async Task AssignSubscriberToGroupAsync_RejectsWritesToNonHumansGroups()
    {
        var handler = new ScriptedHandler();
        // Cache pre-populate: empty subscriber page, then groups page with one non-Humans group.
        handler.EnqueueJson(HttpStatusCode.OK, """{"data":[],"meta":{"next_cursor":null}}""");
        handler.EnqueueJson(HttpStatusCode.OK,
            """{"data":[{"id":"99","name":"Newsletter","created_at":"2026-01-01 00:00:00","active_count":0,"unsubscribed_count":0,"unconfirmed_count":0,"bounced_count":0,"junk_count":0}],"meta":{"current_page":1,"last_page":1}}""");
        var client = NewClient(handler);

        var act = async () => await client.AssignSubscriberToGroupAsync("sub-1", "99");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Humans - *");
    }

    [HumansFact]
    public async Task UnassignSubscriberFromGroupAsync_RejectsWritesToNonHumansGroups()
    {
        var handler = new ScriptedHandler();
        handler.EnqueueJson(HttpStatusCode.OK, """{"data":[],"meta":{"next_cursor":null}}""");
        handler.EnqueueJson(HttpStatusCode.OK,
            """{"data":[{"id":"99","name":"Newsletter","created_at":"2026-01-01 00:00:00","active_count":0,"unsubscribed_count":0,"unconfirmed_count":0,"bounced_count":0,"junk_count":0}],"meta":{"current_page":1,"last_page":1}}""");
        var client = NewClient(handler);

        var act = async () => await client.UnassignSubscriberFromGroupAsync("sub-1", "99");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Humans - *");
    }

    [HumansFact]
    public async Task BulkImportSubscribersToGroupAsync_NonHumansGroup_IsRejected()
    {
        var handler = new ScriptedHandler();
        handler.EnqueueJson(HttpStatusCode.OK, """{"data":[],"meta":{"next_cursor":null}}""");
        handler.EnqueueJson(HttpStatusCode.OK,
            """{"data":[{"id":"99","name":"Newsletter","created_at":"2026-01-01 00:00:00","active_count":0,"unsubscribed_count":0,"unconfirmed_count":0,"bounced_count":0,"junk_count":0}],"meta":{"current_page":1,"last_page":1}}""");
        var client = NewClient(handler);

        var act = async () => await client.BulkImportSubscribersToGroupAsync(
            "99", ["a@example.com"]);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Humans - *");
    }

    private static MailerLiteClient NewClient(HttpMessageHandler handler) =>
        new(new StubHttpClientFactory(handler),
            NodaTime.SystemClock.Instance,
            NullLogger<MailerLiteClient>.Instance);

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();
        public void EnqueueJson(HttpStatusCode status, string body)
            => _responses.Enqueue(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            => Task.FromResult(_responses.Count > 0
                ? _responses.Dequeue()
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
                });
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { BaseAddress = new Uri("https://example.test/") };
    }
}
