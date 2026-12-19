using System.Text.Json;
using Humans.Didit.Contracts;
using Humans.Didit.Services;
using Humans.LLMs.Contracts;
using Humans.Pleo.Contracts;
using Humans.Pleo.Services;
using Humans.Stripe.Domain;
using Humans.Stripe.Services;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain;
using Humans.Tickets.Services.Checkout;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Localization;

/// <summary>Provider inputs only. The real section sync, checkout, read and authorization paths stay in place.</summary>
internal static class ScreenProviders
{
    internal const string PleoEntry = "screen-card";
    internal const string PleoReceipt = "screen-receipt";
    internal const string AgentAnswer = "Synthetic agent answer";
    internal const string StripeTransaction = "screen-payment";
    internal const string Platform = "screen-counter";
    private const string Account = "screen-account";

    private static async IAsyncEnumerable<LLMStreamEvent> WordingResultAsync()
    {
        await Task.Yield();
        yield return new("""{"questions":[{"number":1,"hears":"Synthetic wording result"}]}""", null, null);
        yield return new(null, null, new LLMUsage(0, 0, 0, 0, "end_turn"));
    }

    private static async IAsyncEnumerable<LLMStreamEvent> AgentResultAsync()
    {
        await Task.Yield();
        yield return new(AgentAnswer, null, null);
        yield return new(null, null, new LLMUsage(0, 0, 0, 0, "end_turn"));
    }

    public static void Configure(IServiceCollection services)
    {
        // Never start a real identity check or call a model. Keep the owner check and the wording parser.
        services.RemoveAll<IDiditService>();
        services.AddSingleton<IDiditService, FakeDiditService>();
        var wording = Substitute.For<ILLMsService>();
        wording.StreamAsync(Arg.Any<LLMRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
            string.Equals(call.Arg<LLMRequest>().Caller, "Agent", StringComparison.Ordinal)
                ? AgentResultAsync() : WordingResultAsync());
        wording.GetPrice(Arg.Any<string>()).Returns(new LLMModelPrice(0m, 0m, 0m));
        services.RemoveAll<ILLMsService>();
        services.AddSingleton(wording);

        var platform = Substitute.For<ITicketingPlatform>();
        platform.Key.Returns(Platform);
        platform.Setup.Returns(new PlatformSetup("Screen counter", "Local demo", null, [], null, []));
        platform.IsConfigured.Returns(true);
        services.AddSingleton(platform);
        services.RemoveAll<ITicketDelivery>();

        var card = Substitute.For<IPleoClient>();
        card.IsConfigured.Returns(true);
        card.SearchEntriesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            JsonSerializer.SerializeToElement(new
            {
                id = PleoEntry, family = "CARD_PURCHASE", subFamily = "IN_STORE", status = "COMPLETED",
                transactionValue = new { currency = "EUR", minors = 500 },
                merchant = new { name = "Screen market" },
                note = "Screen card purchase",
            }),
        ]);
        card.SearchAccountsAsync(Arg.Any<CancellationToken>()).Returns([]);
        card.SearchCategoriesAsync(Arg.Any<CancellationToken>()).Returns([]);
        card.ListEmployeesAsync(Arg.Any<CancellationToken>()).Returns([]);
        card.GetBalanceAsync(Arg.Any<CancellationToken>()).Returns(new PleoBalanceWire("EUR", 500L, 500L, 0L));
        card.GetReceiptFileAsync(PleoEntry, PleoReceipt, Arg.Any<CancellationToken>())
            .Returns(new PleoReceiptFile(ScreenFile.Png.Bytes, ScreenFile.Png.ContentType));
        services.RemoveAll<IPleoClient>();
        services.AddSingleton(card);

        services.PostConfigure<StripeMirrorOptions>(settings =>
            settings.Accounts = [new StripeMirrorAccount { Id = Account, Name = "Screen till", ApiKey = "in-memory-test-double" }]);
        services.RemoveAll<IStripeMirrorClient>();
        services.AddSingleton(sp =>
        {
            var now = sp.GetRequiredService<IClock>().GetCurrentInstant();
            var payments = Substitute.For<IStripeMirrorClient>();
            var fee = new StripeBalanceTransaction
            {
                Id = StripeTransaction,
                AccountId = Account,
                Type = "charge",
                ReportingCategory = "charge",
                Currency = "EUR",
                Amount = 500L,
                Fee = 10L,
                Net = 490L,
                Status = "available",
                Created = now,
                AvailableOn = now,
                Description = "Screen transaction",
                Raw = "{}",
            };
            payments.FetchAsync(Arg.Is<StripeMirrorAccount>(a => string.Equals(a.Id, Account, StringComparison.Ordinal)), Arg.Any<CancellationToken>())
                .Returns(new StripeAccountFetch([fee], [], []));
            return payments;
        });
    }

    public static async Task<(Guid Order, Guid Ticket)> ImportAsync(IServiceProvider sp, Guid ticketingId, ScreenFixture fixture)
    {
        if (await sp.GetRequiredService<IPleoAdminService>().SyncAsync() != PleoSyncOutcome.Synced)
            throw new InvalidOperationException("The synthetic card purchase did not import.");
        if (await sp.GetRequiredService<IStripeMirrorAdminService>().SyncAsync() != StripeSyncOutcome.Synced)
            throw new InvalidOperationException("The synthetic transaction did not import.");

        // A real historical row makes the negative barcode lookup meaningful without running a vendor sync.
        var archive = sp.GetRequiredService<ITicketRepository>();
        var then = sp.GetRequiredService<IClock>().GetCurrentInstant() - Duration.FromDays(365);
        var previous = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "old-order",
            VendorEventId = "past-screen-event",
            BuyerName = "Dev Volunteer",
            BuyerEmail = "dev-volunteer@localhost",
            MatchedUserId = fixture.People["volunteer"],
            PaymentStatus = TicketPaymentStatus.Paid,
            Currency = "EUR",
            TotalAmount = 100m,
            PurchasedAt = then,
            SyncedAt = then,
        };
        var archiveDb = sp.GetRequiredService<TicketsDbContext>();
        archiveDb.TicketOrders.Add(previous);
        await archiveDb.SaveChangesAsync();
        await archive.UpsertAttendeesAsync([new TicketAttendee
        {
            Id = Guid.NewGuid(), TicketOrderId = previous.Id, VendorTicketId = "old-ticket", VendorEventId = previous.VendorEventId,
            AttendeeName = previous.BuyerName, AttendeeEmail = previous.BuyerEmail, MatchedUserId = previous.MatchedUserId,
            TicketTypeName = "Entry", Price = 100m, Barcode = "screen-volunteer", Status = TicketAttendeeStatus.Valid, SyncedAt = then,
        }]);

        var checkout = sp.GetRequiredService<ITicketCheckoutService>();
        foreach (var slug in ScreenFixture.TicketHolders)
        {
            var sale = await checkout.StartCheckoutAsync(
                new StartCheckout(ticketingId, true, null, 0, null, new Uri("http://127.0.0.1/"), "en"), fixture.People[slug]);
            if (sale.OrderId is null || sale.PaymentUrl is not null)
                throw new InvalidOperationException($"Expected an issued zero-price order for {slug}: {sale.Refusal}.");
        }

        // Camping eligibility follows event participation, not legacy vendor holdings.
        var tickets = sp.GetRequiredService<ITicketService>();
        foreach (var (slug, id) in fixture.People)
        {
            var rows = await tickets.GetParticipationsAsync(id);
            if (rows.Any(p => p.EventSettingsId == fixture.EventId && p.HasTicket) !=
                ScreenFixture.TicketHolders.Contains(slug, StringComparer.Ordinal))
                throw new InvalidOperationException($"Unexpected current-event ticket status for {slug}.");
        }
        var ticket = (await checkout.GetTicketsForSettingsAsync(ticketingId))
            .Single(t => t.HolderUserId == fixture.People["shifts-admin"]);
        return (ticket.OrderId, ticket.Id);
    }
}
