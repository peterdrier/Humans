using System.Reflection;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Enums;
using Humans.Base.Helpers;
using Humans.Camps.Contracts;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Humans.Store.Mcp;
using Humans.Store.Services;
using Humans.Stripe.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Store.Tests.Mcp;

public sealed class StoreCampsToolTests
{
    private const string Iban = "ES9121000418450200051332";

    private static readonly Guid AlphaSeason = Guid.NewGuid();
    private static readonly Guid BetaSeason = Guid.NewGuid();
    private static readonly Guid IceId = Guid.NewGuid();
    private static readonly Guid PalletId = Guid.NewGuid();

    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly List<Order> _orders = [];
    private readonly FakeCurrentUserContext _signedIn = new FakeCurrentUserContext().AsUser(Guid.NewGuid());
    private readonly StoreCampsTool _tool;

    public StoreCampsToolTests()
    {
        var clock = new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0));
        var settings = Substitute.For<ISettingsService>();
        var burn = BurnFixtures.Burn(year: 2026);
        settings.GetActiveEventSettings().Returns(burn);
        settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([burn]);
        var camps = Substitute.For<ICampService>();
        camps.GetCampsForYearAsync(2026, Arg.Any<CancellationToken>())
            .Returns([Camp(AlphaSeason, "alpha"), Camp(BetaSeason, "Beta")]);
        var teams = Substitute.For<ITeamService>();
        teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>());

        Product[] products =
        [
            new() { Id = IceId, Year = 2026, Name = "Ice", UnitPriceEur = 10m, VatRatePercent = 21m, HoldedRevenueAccountNum = 75900002 },
            new() { Id = PalletId, Year = 2026, Name = "Pallet", UnitPriceEur = 10m, VatRatePercent = 21m, DepositAmountEur = 5m, HoldedRevenueAccountNum = 75900003 },
        ];
        _repo.GetAllProductsForYearAsync(2026, Arg.Any<CancellationToken>()).Returns(products);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(products);
        _repo.GetInvoicesForOrdersAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new StoreSettings { SimplifiedInvoiceThresholdEur = 100m });
        _repo.GetOrdersForYearAsync(2026, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(_orders);

        var caller = TestStoreCaller.Create(_signedIn);
        var events = new StoreEvents(settings, clock);
        var audit = Substitute.For<IAuditLogService>();
        var service = new Service(
            _repo, audit, Substitute.For<IAuditViewerService>(), camps, teams,
            Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), clock, settings, Substitute.For<IStripeService>(),
            new CatalogService(_repo, audit, clock, Substitute.For<IHoldedService>(), events, caller, NullLogger<CatalogService>.Instance),
            events, caller, NullLogger<Service>.Instance);
        var invoices = new InvoiceService(
            _repo, audit, clock, Substitute.For<IHoldedService>(), Substitute.For<IHoldedWrite>(), Substitute.For<IStripeService>(),
            Substitute.For<IFinanceService>(), service, caller, NullLogger<InvoiceService>.Instance);
        _tool = new StoreCampsTool(invoices, service, FixedOrgTimeZone.Madrid);
    }

    /// <summary>An Open camp order of <paramref name="qty"/> ice at EUR 12.10 each, identified unless told not to.</summary>
    private Order AddOrder(Guid season, int qty = 2, bool identified = true, decimal paid = 0m)
    {
        var id = Guid.NewGuid();
        var order = new Order
        {
            Id = id,
            CampSeasonId = season,
            Year = 2026,
            State = OrderState.Open,
            CounterpartyName = "Camp SL",
            CounterpartyAddress = "Calle 1",
            CounterpartyVatId = identified ? "B12345678" : null,
            Lines = { new OrderLine { Id = Guid.NewGuid(), OrderId = id, ProductId = IceId, Qty = qty, UnitPriceSnapshot = 10m, VatRateSnapshot = 21m } },
        };
        if (paid != 0m) Pay(order, PaymentMethod.BankTransfer, paid);
        _orders.Add(order);
        return order;
    }

    private static void Pay(Order order, PaymentMethod method, decimal amount,
        PaymentStatus status = PaymentStatus.Paid, Guid? productId = null) =>
        order.Payments.Add(new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            AmountEur = amount,
            MethodName = method,
            Status = status,
            ProductId = productId,
        });

    private Task<StoreCampList> ListAsync(string? status = null) =>
        _tool.ListAsync(2026, status, Xunit.TestContext.Current.CancellationToken);

    private static StoreCampRow RowOf(StoreCampList list, Order order) => list.Camps.Single(r => r.Order == order.Id);

    [HumansFact]
    public void Tool_AnyCaller_NeedsStoreManage() =>
        typeof(StoreCampsTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(StorePolicies.Manage);

    [HumansFact]
    public async Task List_SettledIdentifiedOrder_IsReady()
    {
        var order = AddOrder(AlphaSeason, paid: 24.20m);

        var row = RowOf(await ListAsync(), order);

        row.Status.Should().Be("ready");
        row.Reason.Should().BeNull();
        row.Camp.Should().Be("alpha");
        row.Total.Should().Be("24.20");
        row.Balance.Should().Be("0.00");
    }

    [HumansFact]
    public async Task List_OrderStillOwing_GivesPlanReason()
    {
        var order = AddOrder(AlphaSeason, paid: 20m);

        var row = RowOf(await ListAsync(), order);

        row.Status.Should().Be("not ready");
        row.Reason.Should().Be("The camp still owes EUR 4.20; it must pay, or the shortfall be written off, before invoicing.");
    }

    [HumansFact]
    public async Task List_NoTaxIdAboveThreshold_GivesCounterpartyReason()
    {
        var order = AddOrder(AlphaSeason, qty: 10, identified: false, paid: 121m);

        var row = RowOf(await ListAsync(), order);

        row.Status.Should().Be("not ready");
        row.Reason.Should().Be("An order of EUR 121.00 needs a full factura: fill in the counterparty's "
            + "name, address and tax id (or passport number) first.");
    }

    [HumansFact]
    public async Task List_IssuedOrder_ShowsInvoiceWithMaskedNote()
    {
        var order = AddOrder(AlphaSeason, paid: 24.20m);
        order.State = OrderState.InvoiceIssued;
        order.IssuedInvoiceId = Guid.NewGuid();
        var note = $"Bank line from {Iban} not in the feed.";
        _repo.GetInvoicesForOrdersAsync(Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(order.Id)), Arg.Any<CancellationToken>())
            .Returns([new Invoice
            {
                Id = order.IssuedInvoiceId.Value, OrderId = order.Id, HoldedDocId = "doc-7", HoldedDocNumber = "F26-0007",
                IssuedAt = Instant.FromUtc(2026, 8, 31, 23, 30), BookingState = InvoiceBookingState.WaitingForFeed, BookingNote = note,
            }]);

        var row = RowOf(await ListAsync(), order);

        row.Status.Should().Be("invoiced");
        row.Reason.Should().BeNull();
        row.Invoice.Should().Be("F26-0007");
        row.HoldedId.Should().Be("doc-7");
        row.InvoiceDate.Should().Be("2026-09-01", "issued just after midnight in Madrid");
        row.Booking.Should().Be("WaitingForFeed");
        row.BookingNote.Should().Be(IbanFormatter.MaskAllIn(note)).And.NotContain(Iban);
    }

    [HumansFact]
    public async Task List_PaymentSplit_TiesToBalance()
    {
        var id = Guid.NewGuid();
        var order = new Order
        {
            Id = id,
            CampSeasonId = AlphaSeason,
            Year = 2026,
            State = OrderState.Open,
            Lines = { new OrderLine { Id = Guid.NewGuid(), OrderId = id, ProductId = PalletId, Qty = 2, UnitPriceSnapshot = 10m, VatRateSnapshot = 21m, DepositAmountSnapshot = 5m } },
        };
        Pay(order, PaymentMethod.Stripe, 20m);
        Pay(order, PaymentMethod.Stripe, 5m, PaymentStatus.Pending);
        Pay(order, PaymentMethod.Stripe, 9m, PaymentStatus.Failed);
        Pay(order, PaymentMethod.BankTransfer, 5m);
        Pay(order, PaymentMethod.Manual, 2m);
        Pay(order, PaymentMethod.Refund, -3m);
        Pay(order, PaymentMethod.Refund, -1m, PaymentStatus.Pending);
        Pay(order, PaymentMethod.DepositReturn, 4m, productId: PalletId);
        Pay(order, PaymentMethod.WriteOff, 1m);
        _orders.Add(order);

        var row = RowOf(await ListAsync(), order);

        new[] { row.Total, row.Card, row.Bank, row.Other, row.Refunded, row.Returned, row.WrittenOff, row.KeptDeposits, row.Balance }
            .Should().Equal("34.20", "20.00", "5.00", "2.00", "-4.00", "4.00", "1.00", "6.00", "6.20");
    }

    [HumansTheory]
    [InlineData("ready", "ready")]
    [InlineData("NOT_READY", "not ready")]
    [InlineData("invoiced", "invoiced")]
    public async Task List_StatusFilter_ShowsOnlyThatStatus(string filter, string shown)
    {
        AddOrder(AlphaSeason, paid: 24.20m);
        AddOrder(AlphaSeason);
        var issued = AddOrder(BetaSeason, paid: 24.20m);
        issued.State = OrderState.InvoiceIssued;

        var list = await ListAsync(filter);

        list.Camps.SkipLast(1).Should().ContainSingle().Which.Status.Should().Be(shown);
    }

    [HumansFact]
    public async Task List_NobodySignedIn_IsDenied()
    {
        _signedIn.AsNobody();

        var act = () => ListAsync();

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task List_UnknownStatus_Throws()
    {
        var act = () => ListAsync("paid");

        await act.Should().ThrowAsync<McpException>();
    }

    [HumansFact]
    public async Task List_TotalRow_SumsShownRows()
    {
        var beta = AddOrder(BetaSeason, paid: 24.20m);
        var alpha = AddOrder(AlphaSeason, qty: 1, paid: 10m);

        var list = await ListAsync();

        list.Camps.Select(r => r.Order).Should().Equal(alpha.Id, beta.Id, null);
        var total = list.Camps[^1];
        total.Camp.Should().Be("TOTAL");
        total.Status.Should().BeNull();
        new[] { total.Total, total.Bank, total.Card, total.Balance }.Should().Equal("36.30", "34.20", "0.00", "2.10");
    }

    [HumansFact]
    public async Task List_TeamOrder_IsLeftOut()
    {
        var camp = AddOrder(AlphaSeason);
        var team = AddOrder(AlphaSeason);
        team.CampSeasonId = null;
        team.TeamId = Guid.NewGuid();

        var list = await ListAsync();

        list.Camps.Select(r => r.Order).Should().Equal(camp.Id, null);
    }

    private static CampInfo Camp(Guid seasonId, string name)
    {
        var campId = Guid.NewGuid();
        return new CampInfo(
            campId, name, "camp@example.com", "+34600000000", IsSwissCamp: false, TimesAtNowhere: 0,
            Seasons:
            [
                new CampSeasonInfo(
                    seasonId, campId, 2026, null, name, string.Empty, string.Empty, [],
                    CampSeasonStatus.Active, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
                    0, null, null, null, 0, null, null),
            ]);
    }
}
