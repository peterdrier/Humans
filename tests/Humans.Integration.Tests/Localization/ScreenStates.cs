using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Humans.Agent.Models;
using Humans.Agent.Services;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Holded.Contracts;
using Humans.Holded.Services;
using Humans.Integration.Tests.Infrastructure;
using Humans.Store.Services;
using Humans.Tickets.Services.Checkout;
using Humans.Tickets.Services.Delivery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Localization;

/// <summary>A small upload with a real file signature.</summary>
internal sealed record ScreenFile(string Name, string ContentType, byte[] Bytes)
{
    public static readonly ScreenFile Png = new("screen-receipt.png", "image/png", Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));

    public static readonly ScreenFile Pdf = new("screen-invoice.pdf", "application/pdf", "%PDF-1.4\n%%EOF\n"u8.ToArray());
}

/// <summary>Every message the app sends, kept in memory. Nothing is queued or delivered.</summary>
internal sealed class ScreenOutbox : IEmailService
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public IReadOnlyCollection<EmailMessage> Sent => _sent;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Pages and files that render only in a later state: a stored agent conversation, an open and a closed vote,
/// a directed resale link, uploads and an issued invoice. Each state is reached through the owning section's
/// own form or service. Messages stay in <see cref="ScreenOutbox"/>, addressed only to the synthetic personas.
/// </summary>
internal sealed partial record ScreenStates(
    Guid Conversation, Guid VotingAssembly, Guid OpenVote, Guid ClosedVote, string ResaleToken,
    string CodeToken, Guid Attachment)
{
    internal const string AgentQuestion = "Screen agent question";

    public static void Configure(IServiceCollection services)
    {
        services.RemoveAll<IEmailService>();
        services.AddSingleton<ScreenOutbox>();
        services.AddSingleton<IEmailService>(sp => sp.GetRequiredService<ScreenOutbox>());
        // Uploads never reach the checkout's wwwroot.
        services.RemoveAll<IFileStorage>();
        services.AddSingleton<IFileStorage, InMemoryFileStorage>();
    }

    public static async Task<ScreenStates> CreateAsync(HumansWebApplicationFactory factory, ScreenFixture fixture,
        ScreenForms admin, ScreenRecords records, Guid ticketingId, Guid assemblyId)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var conversation = await ConverseAsync(sp, admin, fixture.People["volunteer"]);
        var (votingAssembly, openVote, closedVote) = await VoteAsync(sp, admin, fixture.People["admin"], assemblyId);
        var resale = await InviteAsync(factory, sp, admin, fixture, ticketingId);
        var attachment = await AttachAsync(factory, records);
        await InvoiceAsync(factory, sp, admin, records);

        var outbox = sp.GetRequiredService<ScreenOutbox>();
        if (outbox.Sent.Count == 0 || outbox.Sent.Any(m => !m.RecipientEmail.EndsWith("@localhost", StringComparison.Ordinal)))
            throw new InvalidOperationException("A screen message went to a non-synthetic recipient: "
                + string.Join(", ", outbox.Sent.Select(m => m.RecipientEmail).Distinct(StringComparer.Ordinal)));

        var ticket = (await sp.GetRequiredService<ITicketCheckoutService>().GetTicketsForSettingsAsync(ticketingId))
            .Single(t => t.HolderUserId == fixture.People["shifts-admin"]);
        var code = sp.GetRequiredService<TicketCodeImages>().ImageUrl(ticket.Barcode).Segments[^1];
        return new(conversation, votingAssembly, openVote, closedVote, resale, code, attachment);
    }

    /// <summary>The model answers from <see cref="ScreenProviders"/>; no provider is called.</summary>
    private static async Task<Guid> ConverseAsync(IServiceProvider sp, ScreenForms admin, Guid member)
    {
        await admin.PostAsync("/Agent/Admin/Settings", ("Enabled", "true"), ("DailyMessageCap", "30"),
            ("HourlyMessageCap", "10"), ("DailyTokenCap", "50000"), ("RetentionDays", "90"));
        var conversation = Guid.Empty;
        await foreach (var token in sp.GetRequiredService<IAgentService>().AskAsync(
                           new AgentTurnRequest(Guid.Empty, member, AgentQuestion, "en")))
        {
            if (token.Finalizer is { ConversationId: var id } && id != Guid.Empty)
                conversation = id;
        }
        return conversation != Guid.Empty ? conversation
            : throw new InvalidOperationException("The agent stored no conversation.");
    }

    /// <summary>
    /// A second assembly whose two motions open together; one is then stopped, which stores its tally. The
    /// first assembly stays an unannounced draft for the negative checks.
    /// </summary>
    private static async Task<(Guid Assembly, Guid Open, Guid Closed)> VoteAsync(
        IServiceProvider sp, ScreenForms admin, Guid adminId, Guid draftAssembly)
    {
        var votes = sp.GetRequiredService<IAssemblyVoteService>();
        var draft = (await votes.GetAssemblyDraftAsync(draftAssembly))
            ?? throw new InvalidOperationException("The draft assembly is missing.");
        var notes = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Synthetic voting notes" };
        var assembly = await votes.CreateAssemblyAsync(draft with { Location = "Screen voting hall", Intro = notes }, adminId)
            ?? throw new InvalidOperationException("The voting assembly was refused.");
        async Task<Guid> MotionAsync(string title, int order)
        {
            var (id, result) = await votes.CreateDraftAsync(new AssemblyVoteDraft(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = title }, notes, "en", null,
                AssemblyVoteKind.YesNo, RequiredMajority.Simple, IndicativeAudience.None, BallotDisclosure.BoardOnly,
                null, draft.StartsAt + Duration.FromHours(3), [], assembly, order), adminId);
            return id ?? throw new InvalidOperationException($"The motion {title} was refused: {result}.");
        }

        var open = await MotionAsync("Screen open motion", 1);
        var closed = await MotionAsync("Screen closed motion", 2);
        await admin.PostAsync($"/Governance/Assembly/Admin/{assembly}/OpenVoting", ("boardOnly", "false"));
        await admin.PostAsync($"/Governance/Votes/Admin/{closed}/Stop", ("assemblyId", assembly.ToString()));
        if (await votes.GetResultsAsync(closed) is null || await votes.GetResultsAsync(open) is not null)
            throw new InvalidOperationException("Expected one open and one closed motion.");
        return (assembly, open, closed);
    }

    /// <summary>The coordinator offers their ticket and sends its link to the Board persona, who holds none.</summary>
    private static async Task<string> InviteAsync(
        HumansWebApplicationFactory factory, IServiceProvider sp, ScreenForms admin, ScreenFixture fixture, Guid ticketingId)
    {
        await admin.PostAsync($"/Tickets/Admin/Sales/{ticketingId}/Resale/Open", ("open", "true"));
        var ticket = (await sp.GetRequiredService<ITicketCheckoutService>().GetTicketsForSettingsAsync(ticketingId))
            .Single(t => t.HolderUserId == fixture.People["coordinator"]);
        using var holder = await ScreenForms.SignInAsync(factory, "coordinator");
        await holder.PostAsync($"/Tickets/Buy/Mine/{ticket.Id}/Offer");
        await holder.PostAsync($"/Tickets/Buy/Mine/{ticket.Id}/Invite", ("inviteeEmail", "dev-board@localhost"));
        var invitation = sp.GetRequiredService<ScreenOutbox>().Sent
            .SingleOrDefault(m => string.Equals(m.RecipientEmail, "dev-board@localhost", StringComparison.Ordinal)
                && ResaleLink().IsMatch(m.HtmlBody))
            ?? throw new InvalidOperationException("No resale link was sent to the Board persona.");
        return ResaleLink().Match(invitation.HtmlBody).Groups["token"].Value;
    }

    private static async Task<Guid> AttachAsync(HumansWebApplicationFactory factory, ScreenRecords records)
    {
        using var member = await ScreenForms.SignInAsync(factory, "volunteer");
        var edit = await member.UploadAsync(
            $"/Expenses/{records.Expense}/Lines/{records.Line}/Attach", "file", ScreenFile.Png);
        var match = AttachmentLink().Match(await member.GetStringAsync(edit));
        return match.Success ? Guid.Parse(match.Groups["id"].Value)
            : throw new InvalidOperationException("The expense line shows no attachment.");
    }

    /// <summary>
    /// The camp lead orders one bottle, an admin records its payment, and the order is invoiced against the
    /// in-memory Holded double in <see cref="ScreenRecords"/>.
    /// </summary>
    private static async Task InvoiceAsync(
        HumansWebApplicationFactory factory, IServiceProvider sp, ScreenForms admin, ScreenRecords records)
    {
        var order = $"/Store/Order/{records.Order}";
        using (var lead = await ScreenForms.SignInAsync(factory, "barrio-1-lead"))
            await lead.PostAsync(order + "/AddLine", ("productId", records.Product.ToString()), ("qty", "1"));
        var invoices = sp.GetRequiredService<InvoiceService>();
        var due = (await invoices.GetInvoicePlanAsync(records.Order))?.TotalEur
            ?? throw new InvalidOperationException("The order has nothing to invoice.");
        var today = sp.GetRequiredService<IClock>().GetCurrentInstant().InUtc().Date.ToInvariantDate();
        await admin.PostAsync(order + "/RecordPayment", ("method", "BankTransfer"),
            ("amountEur", due.ToString(CultureInfo.InvariantCulture)), ("externalRef", "screen-movement"), ("valueDate", today));
        var plan = await invoices.GetInvoicePlanAsync(records.Order);
        if (plan?.Refusal is { } refusal)
            throw new InvalidOperationException(refusal);

        sp.GetRequiredService<IHoldedClient>()
            .GetSalesDocumentAsync(Arg.Any<HoldedSalesDocumentKind>(), ScreenRecords.Invoice, Arg.Any<CancellationToken>())
            .Returns(new HoldedSalesDocumentDto
            {
                Id = ScreenRecords.Invoice,
                DocNumber = "SCREEN-1",
                IsDraft = false,
                Subtotal = plan!.SubtotalEur,
                Tax = plan.TaxEur,
                Total = plan.TotalEur,
                Lines = [],
                RawJson = "{}",
            });
        await admin.PostAsync(order + "/IssueInvoice");
        if (await invoices.GetInvoiceAsync(records.Order) is null)
            throw new InvalidOperationException("The order was not invoiced.");
    }

    [GeneratedRegex("/Tickets/Buy/Resale/(?<token>[A-Za-z0-9_-]+)", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ResaleLink();

    [GeneratedRegex("/Expenses/Attachment/(?<id>[0-9a-f-]{36})", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex AttachmentLink();
}
