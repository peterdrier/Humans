using AwesomeAssertions;
using Humans.Stripe.Contracts;
using Humans.Stripe.Data;
using Humans.Stripe.Domain;
using Humans.Stripe.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Humans.Users.Contracts;

namespace Humans.Stripe.Tests.Mirror;

public sealed class StripeMirrorSyncTests
{
    private static readonly StripeMirrorAccount Tickets = new() { Name = "Tickets", Id = "acct_t", ApiKey = "sk_org_x" };
    private static readonly StripeMirrorAccount Store = new() { Name = "Store", Id = "acct_s", ApiKey = "sk_org_x" };

    private readonly Repository _repo;
    private readonly IStripeMirrorClient _client = Substitute.For<IStripeMirrorClient>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly StripeMirrorService _service;

    public StripeMirrorSyncTests()
    {
        var options = TestDbOptions.InMemory<StripeDbContext>();
        _repo = new Repository(new TestDbContextFactory<StripeDbContext>(options));
        var accounts = new StripeMirrorOptions
        {
            Accounts = [Tickets, Store, new StripeMirrorAccount { Name = "ICE", Id = "acct_i", KeyVariable = "STRIPE_ICE_READ_KEY" }],
        };
        _service = new StripeMirrorService(_repo, _client, Options.Create(accounts),
            new FakeClock(Instant.FromUtc(2026, 11, 5, 12, 0)), _users, NullLogger<StripeMirrorService>.Instance);
    }

    private static StripeBalanceTransaction Txn(string id, string account, long net, string category = "charge",
        string? name = null, string? email = null, string? pi = null, string? metadata = null) => new()
        {
            Id = id,
            AccountId = account,
            Type = category,
            ReportingCategory = category,
            Currency = "EUR",
            Amount = net,
            Net = net,
            Created = Instant.FromUtc(2026, 7, 1, 10, 0),
            AvailableOn = Instant.FromUtc(2026, 7, 3, 0, 0),
            CustomerName = name,
            CustomerEmail = email,
            PaymentIntentId = pi,
            Metadata = metadata,
            Raw = $$"""{"id":"{{id}}"}""",
        };

    private void Returns(StripeMirrorAccount account, params StripeBalanceTransaction[] rows) =>
        _client.FetchAsync(account, Arg.Any<CancellationToken>()).Returns(new StripeAccountFetch(rows, [],
            [new StripeBalance { AccountId = account.Id, Currency = "EUR", Available = rows.Sum(r => r.Net) }]));

    public enum SyncBoundary { InitialSave, Read, BeforeReplace, AfterReplace, DetachedSave, InitialSaveFailure, UnrelatedCancellation }

    [HumansTheory]
    [Xunit.InlineData(SyncBoundary.InitialSave)]
    [Xunit.InlineData(SyncBoundary.Read)]
    [Xunit.InlineData(SyncBoundary.BeforeReplace)]
    [Xunit.InlineData(SyncBoundary.AfterReplace)]
    [Xunit.InlineData(SyncBoundary.DetachedSave)]
    [Xunit.InlineData(SyncBoundary.InitialSaveFailure)]
    [Xunit.InlineData(SyncBoundary.UnrelatedCancellation)]
    public async Task Sweep_Shutdown_RespectsCommitBoundary(SyncBoundary boundary)
    {
        using var shutdown = new CancellationTokenSource();
        var now = Instant.FromUtc(2026, 11, 5, 12, 0);
        var previous = now - Duration.FromDays(1);
        var state = new StripeSyncState { AccountId = Tickets.Id, LastSyncAt = previous, LastCount = 12, LastError = "Earlier diagnostic" };
        var repository = Substitute.For<IStripeMirrorRepository>();
        repository.GetSyncStatesAsync(shutdown.Token).Returns([state]);
        var canceled = new OperationCanceledException("Dependency canceled");
        CancellationToken? completionToken = null;
        repository.SaveSyncStateAsync(state, Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (state.SyncStatus == StripeSyncStatus.Running)
            {
                if (boundary == SyncBoundary.InitialSaveFailure) throw new IOException("Cannot start account");
                if (boundary != SyncBoundary.InitialSave) return;
                await shutdown.CancelAsync();
                throw canceled;
            }
            if (state.SyncStatus == StripeSyncStatus.Idle && state.LastSyncAt == now)
            {
                completionToken = call.Arg<CancellationToken>();
                if (boundary == SyncBoundary.DetachedSave) throw canceled;
            }
        });
        _client.FetchAsync(Tickets, shutdown.Token).Returns(async _ =>
        {
            if (boundary == SyncBoundary.UnrelatedCancellation) throw canceled;
            if (boundary is SyncBoundary.Read or SyncBoundary.BeforeReplace)
            {
                await shutdown.CancelAsync();
                if (boundary == SyncBoundary.Read) throw canceled;
            }
            return new StripeAccountFetch([], [], []);
        });
        repository.ReplaceAccountAsync(Arg.Any<StripeAccountSnapshot>(), now, shutdown.Token).Returns(async _ =>
        {
            if (boundary is SyncBoundary.AfterReplace or SyncBoundary.DetachedSave) await shutdown.CancelAsync();
        });
        var service = new StripeMirrorService(repository, _client, Options.Create(new StripeMirrorOptions { Accounts = [Tickets] }),
            new FakeClock(now), _users, NullLogger<StripeMirrorService>.Instance);
        var action = () => service.SyncAsync(shutdown.Token);

        if (boundary == SyncBoundary.AfterReplace)
        {
            (await action()).Should().Be(StripeSyncOutcome.Synced);
            state.SyncStatus.Should().Be(StripeSyncStatus.Idle);
            state.LastSyncAt.Should().Be(now);
            completionToken.Should().Be(CancellationToken.None);
        }
        else if (boundary is SyncBoundary.DetachedSave or SyncBoundary.InitialSaveFailure or SyncBoundary.UnrelatedCancellation)
        {
            (await action()).Should().Be(StripeSyncOutcome.SomeFailed);
            state.SyncStatus.Should().Be(StripeSyncStatus.Error);
            if (boundary == SyncBoundary.DetachedSave) completionToken.Should().Be(CancellationToken.None);
        }
        else
        {
            var error = await action.Should().ThrowAsync<OperationCanceledException>();
            if (boundary == SyncBoundary.BeforeReplace) error.Which.CancellationToken.Should().Be(shutdown.Token);
            else error.Which.Should().BeSameAs(canceled);
            state.SyncStatus.Should().Be(StripeSyncStatus.Idle);
            state.LastError.Should().Be("Earlier diagnostic");
            state.LastSyncAt.Should().Be(previous);
            state.LastCount.Should().Be(12);
            await repository.DidNotReceiveWithAnyArgs().ReplaceAccountAsync(default!, default);
            await repository.Received(1).SaveSyncStateAsync(state, CancellationToken.None);
        }
    }

    [HumansFact]
    public async Task Sweep_ShutdownAfterFailure_KeepsFailure()
    {
        using var shutdown = new CancellationTokenSource();
        var failure = new IOException("Tickets unavailable");
        _client.FetchAsync(Tickets, shutdown.Token).ThrowsAsync(failure);
        _client.FetchAsync(Store, shutdown.Token).Returns(async Task<StripeAccountFetch> (_) =>
        {
            await shutdown.CancelAsync();
            throw new OperationCanceledException(shutdown.Token);
        });

        var action = () => _service.SyncAsync(shutdown.Token);
        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*1*account*fail*");
        var states = await _repo.GetSyncStatesAsync();
        states.Single(s => string.Equals(s.AccountId, Tickets.Id, StringComparison.Ordinal)).LastError.Should().Be(failure.Message);
        states.Single(s => string.Equals(s.AccountId, Store.Id, StringComparison.Ordinal)).SyncStatus.Should().Be(StripeSyncStatus.Idle);
    }

    [HumansFact]
    public async Task Sweep_OneAccount_LeavesOthers()
    {
        Returns(Tickets, Txn("t1", "acct_t", 100), Txn("t2", "acct_t", 200));
        Returns(Store, Txn("s1", "acct_s", 50));
        (await _service.SyncAsync()).Should().Be(StripeSyncOutcome.Synced);

        Returns(Tickets, Txn("t2", "acct_t", 250));
        _client.FetchAsync(Store, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("Stripe down"));
        (await _service.SyncAsync()).Should().Be(StripeSyncOutcome.SomeFailed);

        var rows = await _repo.GetTransactionsAsync();
        rows.Select(t => t.Id).Should().BeEquivalentTo(["t2", "s1"]);
        rows.Single(t => string.Equals(t.Id, "t2", StringComparison.Ordinal)).Net.Should().Be(250);
        var states = await _repo.GetSyncStatesAsync();
        states.Single(s => string.Equals(s.AccountId, "acct_s", StringComparison.Ordinal)).Should().Match<StripeSyncState>(s =>
            s.SyncStatus == StripeSyncStatus.Error && string.Equals(s.LastError, "Stripe down", StringComparison.Ordinal) && s.LastSyncAt != null);
        states.Single(s => string.Equals(s.AccountId, "acct_t", StringComparison.Ordinal)).LastCount.Should().Be(1);
        states.Should().NotContain(s => string.Equals(s.AccountId, "acct_i", StringComparison.Ordinal), "an account without its key is never swept");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Sweep_AccountFails_ContinuesOtherAccounts(bool pairFits)
    {
        var prefix = new string('e', pairFits ? 1998 : 1999);
        _client.FetchAsync(Tickets, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<StripeAccountFetch>(new IOException(prefix + "😀tail")));
        Returns(Store, Txn("healthy", "acct_s", 100));

        (await _service.SyncAsync()).Should().Be(StripeSyncOutcome.SomeFailed);

        var error = (await _repo.GetSyncStatesAsync()).Single(s => string.Equals(s.AccountId, Tickets.Id, StringComparison.Ordinal));
        error.LastError.Should().Be(prefix + (pairFits ? "😀" : ""));
        var encode = () => new System.Text.UTF8Encoding(false, true).GetBytes(error.LastError!);
        encode.Should().NotThrow();
        (await _repo.GetTransactionsAsync()).Should().ContainSingle().Which.Id.Should().Be("healthy");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Sweep_DiagnosticSaveFails_KeepsAccountsIsolated(bool requestAborted)
    {
        Returns(Tickets, Txn("old-ticket", Tickets.Id, 100));
        Returns(Store, Txn("old-store", Store.Id, 50));
        await _service.SyncAsync();
        var oldCursor = (await _repo.GetSyncStatesAsync()).Single(state => string.Equals(state.AccountId, Tickets.Id, StringComparison.Ordinal)).LastSyncAt;
        using var cancellation = new CancellationTokenSource();
        Exception failure = requestAborted
            ? new OperationCanceledException(cancellation.Token)
            : new InvalidOperationException("Stripe unavailable");
        var diagnosticFailure = new IOException("Cannot save account diagnostic");
        var repository = Substitute.For<IStripeMirrorRepository>();
        repository.GetSyncStatesAsync(Arg.Any<CancellationToken>())
            .Returns(call => _repo.GetSyncStatesAsync(call.Arg<CancellationToken>()));
        repository.ReplaceAccountAsync(Arg.Any<StripeAccountSnapshot>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(call => _repo.ReplaceAccountAsync(call.Arg<StripeAccountSnapshot>(), call.Arg<Instant>(), call.Arg<CancellationToken>()));
        var failDiagnostic = true;
        repository.SaveSyncStateAsync(Arg.Any<StripeSyncState>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var state = call.Arg<StripeSyncState>();
            if (failDiagnostic && state.SyncStatus != StripeSyncStatus.Running
                && string.Equals(state.AccountId, Tickets.Id, StringComparison.Ordinal))
            {
                call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
                failDiagnostic = false;
                throw diagnosticFailure;
            }
            return _repo.SaveSyncStateAsync(state, call.Arg<CancellationToken>());
        });
        _client.FetchAsync(Tickets, Arg.Any<CancellationToken>()).Returns(async Task<StripeAccountFetch> (_) =>
        {
            if (requestAborted) await cancellation.CancelAsync();
            throw failure;
        });
        Returns(Store, Txn("new-store", Store.Id, 75));
        var logger = new CapturingLogger<StripeMirrorService>();
        var service = new StripeMirrorService(repository, _client,
            Options.Create(new StripeMirrorOptions { Accounts = [Tickets, Store] }),
            new FakeClock(Instant.FromUtc(2026, 11, 6, 12, 0)), _users, logger);

        if (requestAborted)
        {
            var observed = await Xunit.Record.ExceptionAsync(() => service.SyncAsync(cancellation.Token));
            observed.Should().BeSameAs(failure);
        }
        else
        {
            (await service.SyncAsync(cancellation.Token)).Should().Be(StripeSyncOutcome.SomeFailed);
            logger.Entries.Should().Contain(entry => ReferenceEquals(entry.Exception, failure));
        }
        logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Error
            && ReferenceEquals(entry.Exception, diagnosticFailure) && entry.Message.Contains(Tickets.Id, StringComparison.Ordinal));
        (await _repo.GetSyncStatesAsync()).Single(state => string.Equals(state.AccountId, Tickets.Id, StringComparison.Ordinal)).LastSyncAt.Should().Be(oldCursor);
        (await _repo.GetTransactionsAsync()).Select(row => row.Id)
            .Should().BeEquivalentTo(["old-ticket", requestAborted ? "old-store" : "new-store"]);

        Returns(Tickets, Txn("recovered-ticket", Tickets.Id, 125));
        (await service.SyncAsync()).Should().Be(StripeSyncOutcome.Synced);
    }

    [HumansFact]
    public async Task Sweep_NoConfiguredKey_DoesNothing()
    {
        var service = new StripeMirrorService(_repo, _client,
            Options.Create(new StripeMirrorOptions { Accounts = [new StripeMirrorAccount { Name = "Tickets", Id = "acct_t" }] }),
            new FakeClock(Instant.FromUtc(2026, 11, 5, 12, 0)), _users, NullLogger<StripeMirrorService>.Instance);

        (await service.SyncAsync()).Should().Be(StripeSyncOutcome.NotConfigured);
        await _client.DidNotReceiveWithAnyArgs().FetchAsync(default!);
    }

    [HumansFact]
    public void Sweep_Refund_TakesBuyerFromCharge()
    {
        var rows = StripeMirrorService.FillFromSiblings(
        [
            Txn("c", "acct_t", 100, name: "Ana Buyer", email: "ana@example.org", pi: "pi_1"),
            Txn("r", "acct_t", -100, "refund", pi: "pi_1"),
            Txn("x", "acct_t", -5, "refund", pi: "pi_other"),
        ]);

        rows.Single(t => string.Equals(t.Id, "r", StringComparison.Ordinal)).Should().Match<StripeBalanceTransaction>(t =>
            string.Equals(t.CustomerName, "Ana Buyer", StringComparison.Ordinal) && string.Equals(t.CustomerEmail, "ana@example.org", StringComparison.Ordinal));
        rows.Single(t => string.Equals(t.Id, "x", StringComparison.Ordinal)).CustomerName.Should().BeNull();
    }

    [HumansFact]
    public void Sweep_PopulatedBuyerFields_AreNotOverwritten()
    {
        var rows = StripeMirrorService.FillFromSiblings(
        [
            Txn("name", "acct_t", 100, name: "Ana Buyer", pi: "pi_1"),
            Txn("email", "acct_t", 100, name: " ", email: "ana@example.org", pi: "pi_1"),
            Txn("blank", "acct_t", -100, "refund", name: "", email: " ", pi: "pi_1"),
            Txn("partial", "acct_t", -100, "refund", name: "Recorded name", pi: "pi_1"),
        ]);

        rows.Should().OnlyContain(t => string.Equals(t.CustomerEmail, "ana@example.org", StringComparison.Ordinal));
        rows.Where(t => !string.Equals(t.Id, "partial", StringComparison.Ordinal))
            .Should().OnlyContain(t => string.Equals(t.CustomerName, "Ana Buyer", StringComparison.Ordinal));
        rows.Single(t => string.Equals(t.Id, "partial", StringComparison.Ordinal)).CustomerName.Should().Be("Recorded name");
    }

    [HumansTheory]
    [Xunit.InlineData("")]
    [Xunit.InlineData("  ")]
    public void Sweep_BlankIntentId_AttributesNoBuyer(string intent)
    {
        var rows = StripeMirrorService.FillFromSiblings(
        [
            Txn("charge", "acct_t", 100, name: "Ana Buyer", email: "ana@example.org", pi: intent),
            Txn("refund", "acct_t", -100, "refund", pi: intent),
        ]);

        var refund = rows.Single(t => string.Equals(t.Id, "refund", StringComparison.Ordinal));
        refund.CustomerName.Should().BeNull();
        refund.CustomerEmail.Should().BeNull();
    }

    [HumansFact]
    public async Task Search_BuyerEmailOrOrderId_FindsOrder()
    {
        Returns(Tickets,
            Txn("t1", "acct_t", 100, email: "Ana@Example.org", metadata: """{"order_id":"79159110"}"""),
            Txn("t2", "acct_t", 200, name: "Ben"));
        Returns(Store);
        await _service.SyncAsync();

        (await _service.GetTransactionsPageAsync(new(null, null, "ana@example", null))).Rows.Select(r => r.Id)
            .Should().Equal("t1");
        (await _service.GetTransactionsPageAsync(new(null, null, "79159110", null))).Rows.Select(r => r.Id)
            .Should().Equal("t1");
        (await _service.GetTransactionsPageAsync(new("acct_s", null, null, null))).Rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Summary_Totals_ReconcileToBalance()
    {
        var hold = Txn("h", "acct_t", -300, StripeLedger.RiskReserve);
        hold.AvailableOn = Instant.FromUtc(2026, 7, 9, 0, 0);
        var release = Txn("r", "acct_t", 300, StripeLedger.RiskReserve);
        release.AvailableOn = Instant.FromUtc(2026, 7, 20, 0, 0);
        var payout = Txn("p", "acct_t", -900, "payout");
        var minimumHold = Txn("mh", "acct_t", -2500_00, StripeLedger.MinimumBalanceHold);
        var minimumRelease = Txn("mr", "acct_t", 2500_00, "payout_minimum_balance_release");
        _client.FetchAsync(Tickets, Arg.Any<CancellationToken>()).Returns(new StripeAccountFetch(
            [Txn("c", "acct_t", 1000), hold, release, payout, minimumHold, minimumRelease], [],
            [new StripeBalance { AccountId = "acct_t", Currency = "EUR", Available = 90, Pending = 0 }]));
        Returns(Store);
        await _service.SyncAsync();

        var tickets = (await _service.GetSummaryAsync()).Accounts.Single(a => string.Equals(a.Id, "acct_t", StringComparison.Ordinal));

        tickets.Computed.Should().Be(1.00m);
        tickets.Difference.Should().Be(-0.10m, "Stripe holds 0.90 against 1.00 computed");
        tickets.PaidOut.Should().Be(9.00m);
        tickets.ReservePeak!.Held.Should().Be(3.00m);
        tickets.ReservePeak.Date.Should().Be(new LocalDate(2026, 7, 9));
        tickets.ReserveHeldNow.Should().Be(0m);
        tickets.MinimumKept!.Held.Should().Be(2500.00m, "the minimum is kept back from the payout and stays in the balance");
    }

    [HumansFact]
    public async Task AccountActivity_EurRows_SumToMonthlyNet()
    {
        var charge = Txn("c", "acct_t", 970);
        charge.Amount = 1000;
        charge.Fee = 30;
        var hold = Txn("h", "acct_t", -300, StripeLedger.RiskReserve);
        hold.AvailableOn = Instant.FromUtc(2026, 7, 9, 0, 0);
        var refund = Txn("r", "acct_t", -100, "refund");
        var adjustment = Txn("a", "acct_t", -5, "adjustment");
        var payout = Txn("p", "acct_t", -500, "payout");
        payout.Created = Instant.FromUtc(2026, 8, 2, 10, 0);
        var usd = Txn("u", "acct_t", 999);
        usd.Currency = "USD";
        _client.FetchAsync(Tickets, Arg.Any<CancellationToken>()).Returns(new StripeAccountFetch(
            [charge, hold, refund, adjustment, payout, usd],
            [
                new StripePayout { Id = "po_1", AccountId = "acct_t", Amount = 500, Currency = "EUR", Status = "paid",
                    Automatic = false, ArrivalDate = Instant.FromUtc(2026, 8, 3, 0, 0) },
                new StripePayout { Id = "po_usd", AccountId = "acct_t", Amount = 1, Currency = "USD", Status = "paid" },
            ],
            [new StripeBalance { AccountId = "acct_t", Currency = "EUR", Available = 65 }]));
        Returns(Store);
        await _service.SyncAsync();

        var tickets = (await _service.GetAccountActivityAsync()).Single(a => string.Equals(a.AccountId, "acct_t", StringComparison.Ordinal));

        var july = tickets.Months.Single(m => m.Month == 7);
        july.Should().Be(new StripeMonthActivity(2026, 7, 10.00m, 0.30m, -1.00m, -3.00m, 0m, -0.05m));
        july.Net.Should().Be(5.65m, "the month's rows net to 9.70 − 3.00 − 1.00 − 0.05");
        tickets.Months.Single(m => m.Month == 8).Payouts.Should().Be(-5.00m);
        tickets.ReserveHeldEur.Should().Be(3.00m);
        tickets.Payouts.Should().ContainSingle()
            .Which.Should().Be(new StripePayoutInfo("po_1", 5.00m, "paid", false, new LocalDate(2026, 8, 3)));
        (await _service.GetAccountActivityAsync()).Should().NotContain(a => string.Equals(a.AccountId, "acct_s", StringComparison.Ordinal),
            "an account with no EUR row is absent");
    }

    [HumansFact]
    public async Task Sweep_Cancelled_ClearsRunningState()
    {
        using var cts = new CancellationTokenSource();
        _client.FetchAsync(Tickets, Arg.Any<CancellationToken>()).Returns<StripeAccountFetch>(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var act = () => _service.SyncAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await _repo.GetSyncStatesAsync()).Single().SyncStatus.Should().Be(StripeSyncStatus.Idle);
    }

    private static UserEmailInfo Email(string address, bool verified) => new(Guid.NewGuid(), address, verified, false,
        null, null, null, null, Instant.MinValue, Instant.MinValue);

    [HumansFact]
    public async Task Export_UnverifiedEmail_IsExcluded()
    {
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(new UserInfo(
            userId, "Ana", false, "en", Instant.MinValue, null, null, null, null, null, null, null, null, null,
            [Email("Ana@Example.org", verified: true), Email("other@example.org", verified: false)], [], null));
        Returns(Tickets,
            Txn("mine", "acct_t", 100, email: "ana@example.org"),
            Txn("unverified", "acct_t", 200, email: "other@example.org"),
            Txn("theirs", "acct_t", 300, email: "ben@example.org"));
        Returns(Store);
        await _service.SyncAsync();

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);

        slices.Should().ContainSingle().Which.SectionName.Should().Be(StripeMirrorService.PaymentsSlice);
        System.Text.Json.JsonSerializer.Serialize(slices[0].Data).Should().Contain("\"mine\"")
            .And.NotContain("unverified").And.NotContain("theirs");
        _service.ErasureDeclaration[StripeMirrorService.PaymentsSlice].Should().Contain("Art. 17(3)(b)");
    }
}
