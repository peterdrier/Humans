using AwesomeAssertions;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using NodaTime;

namespace Humans.Store.Tests.Data;

public sealed class RepositoryTests
{
    private readonly Repository _repo;

    public RepositoryTests()
    {
        var options = TestDbOptions.InMemory<StoreDbContext>();
        _repo = new Repository(new TestDbContextFactory<StoreDbContext>(options));
    }

    [HumansFact]
    public async Task AddProductAsync_Product_ReadsBackForYear()
    {
        var product = new Product
        {
            Id = Guid.NewGuid(),
            Year = 2026,
            Name = "Tent rental",
            Description = "Rental of a 4-person tent for the event",
            UnitPriceEur = 50m,
            VatRatePercent = 21m,
            DepositAmountEur = 100m,
            OrderableUntil = new LocalDate(2026, 6, 1),
            IsActive = true,
            CreatedAt = Instant.FromUtc(2026, 3, 1, 12, 0),
            UpdatedAt = Instant.FromUtc(2026, 3, 1, 12, 0)
        };

        await _repo.AddProductAsync(product);

        var fetched = await _repo.GetActiveProductsForEventAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));
        fetched.Should().HaveCount(1);
        fetched[0].Id.Should().Be(product.Id);
        fetched[0].Name.Should().Be("Tent rental");
        fetched[0].UnitPriceEur.Should().Be(50m);
        fetched[0].DepositAmountEur.Should().Be(100m);
    }

    [HumansFact]
    public async Task Payments_MissingMethodName_ListedUntilSet()
    {
        var legacyId = Guid.NewGuid();
        await _repo.AddPaymentAsync(new Payment { Id = legacyId, OrderId = Guid.NewGuid(), AmountEur = 10m, Method = PaymentMethod.Stripe });
        await _repo.AddPaymentAsync(new Payment { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), AmountEur = 5m, Method = PaymentMethod.Refund, MethodName = PaymentMethod.Refund });

        (await _repo.GetPaymentsMissingMethodNameAsync()).Select(p => p.Id).Should().Equal(legacyId);

        await _repo.SetPaymentMethodNameAsync(legacyId, PaymentMethod.Stripe);

        (await _repo.GetPaymentsMissingMethodNameAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetActiveProductsForYearAsync_Products_FilteredByYearActive()
    {
        await _repo.AddProductAsync(MakeProduct(year: 2026, isActive: true, name: "A"));
        await _repo.AddProductAsync(MakeProduct(year: 2026, isActive: false, name: "B"));
        await _repo.AddProductAsync(MakeProduct(year: 2025, isActive: true, name: "C"));

        var results = await _repo.GetActiveProductsForEventAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        results.Should().HaveCount(1);
        results[0].Name.Should().Be("A");
    }

    [HumansFact]
    public async Task ProductsForEvent_OwningEvent_IncludesLegacyRows()
    {
        var eventId = Guid.NewGuid();
        var stamped = MakeProduct(year: 2026, isActive: true, name: "Stamped");
        stamped.EventSettingsId = eventId;
        var otherEvent = MakeProduct(year: 2026, isActive: true, name: "Other event");
        otherEvent.EventSettingsId = Guid.NewGuid();
        await _repo.AddProductAsync(stamped);
        await _repo.AddProductAsync(otherEvent);
        await _repo.AddProductAsync(MakeProduct(year: 2026, isActive: true, name: "Legacy"));
        await _repo.AddProductAsync(MakeProduct(year: 2025, isActive: true, name: "Last year"));

        (await _repo.GetAllProductsForEventAsync(new StoreEventKey(eventId, 2026, OwnsUnstampedRows: true)))
            .Select(p => p.Name).Should().BeEquivalentTo("Stamped", "Legacy");
        (await _repo.GetAllProductsForEventAsync(new StoreEventKey(eventId, 2026, OwnsUnstampedRows: false)))
            .Select(p => p.Name).Should().Equal("Stamped");
    }

    [HumansFact]
    public async Task StampEventIds_LegacyRows_GetTheirYearsEvent()
    {
        var eventId = Guid.NewGuid();
        var keptId = Guid.NewGuid();
        var legacy = MakeProduct(year: 2026, isActive: true, name: "Legacy");
        var kept = MakeProduct(year: 2026, isActive: true, name: "Kept");
        kept.EventSettingsId = keptId;
        var unmapped = MakeProduct(year: 2024, isActive: true, name: "Unmapped");
        await _repo.AddProductAsync(legacy);
        await _repo.AddProductAsync(kept);
        await _repo.AddProductAsync(unmapped);
        var order = new Order { Id = Guid.NewGuid(), TeamId = Guid.NewGuid(), Year = 2026 };
        await _repo.AddOrderAsync(order);

        (await _repo.GetUnstampedCountsAsync()).Should().Equal((2024, 1, 0), (2026, 1, 1));
        (await _repo.StampEventIdsAsync(new Dictionary<int, Guid> { [2026] = eventId })).Should().Be(2);

        (await _repo.GetProductByIdAsync(legacy.Id))!.EventSettingsId.Should().Be(eventId);
        (await _repo.GetProductByIdAsync(kept.Id))!.EventSettingsId.Should().Be(keptId);
        (await _repo.GetProductByIdAsync(unmapped.Id))!.EventSettingsId.Should().BeNull();
        (await _repo.GetOrderByIdAsync(order.Id))!.EventSettingsId.Should().Be(eventId);
    }

    [HumansFact]
    public async Task AddOrderAsync_Order_ReadsBackWithLines()
    {
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            CreatedAt = Instant.FromUtc(2026, 3, 1, 12, 0),
            UpdatedAt = Instant.FromUtc(2026, 3, 1, 12, 0)
        };

        await _repo.AddOrderAsync(order);

        var fetched = await _repo.GetOrderWithLinesAsync(orderId);
        fetched.Should().NotBeNull();
        fetched.Id.Should().Be(orderId);
        fetched.Lines.Should().BeEmpty();
        fetched.Payments.Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task GetLineAsync_IssuedOrder_ReturnsEffectiveState(bool hasStateName)
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            State = hasStateName ? OrderState.Open : OrderState.InvoiceIssued,
            StateName = hasStateName ? OrderState.InvoiceIssued : null
        };
        var product = new Product { Id = Guid.NewGuid(), Name = "Ice" };
        var line = new OrderLine { Id = Guid.NewGuid(), OrderId = order.Id, ProductId = product.Id };
        await _repo.AddOrderAsync(order);
        await _repo.AddProductAsync(product);
        await _repo.AddLineAsync(line);

        var result = await _repo.GetLineAsync(line.Id);

        result.Should().NotBeNull();
        result.OrderState.Should().Be(OrderState.InvoiceIssued);
    }

    [HumansFact]
    public async Task SaveIssuedInvoiceAsync_LegacyOrder_WritesStateName()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var orderId = Guid.NewGuid();
        await _repo.AddOrderAsync(new Order { Id = orderId, CampSeasonId = Guid.NewGuid(), Year = 2026 }, ct);
        var order = await _repo.GetOrderWithLinesAsync(orderId, ct);
        order!.State = OrderState.InvoiceIssued;
        order.StateName = OrderState.InvoiceIssued;

        await _repo.SaveIssuedInvoiceAsync(new Invoice { Id = Guid.NewGuid(), OrderId = orderId }, order, ct);

        var saved = await _repo.GetOrderByIdAsync(orderId, ct);
        saved!.StateName.Should().Be(OrderState.InvoiceIssued);
    }

    [HumansFact]
    public async Task GetOrdersWithMissingYearAsync_Orders_OnlyYearZero()
    {
        var missing = new Order
        {
            Id = Guid.NewGuid(),
            CampSeasonId = Guid.NewGuid(),
            Year = 0,
        };
        await _repo.AddOrderAsync(missing);
        await _repo.AddOrderAsync(new Order
        {
            Id = Guid.NewGuid(),
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
        });

        var results = await _repo.GetOrdersWithMissingYearAsync();

        results.Should().ContainSingle().Which.Id.Should().Be(missing.Id);
    }

    [HumansFact]
    public async Task SaveIssuedInvoiceAsync_PaymentSettledMidIssuance_IsKept()
    {
        // The order is read before several slow Holded calls; a Stripe webhook can settle a payment
        // in between. Writing the stale aggregate back would lose the settlement, and there is no
        // concurrency token to catch it.
        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var at = Instant.FromUtc(2026, 3, 1, 12, 0);
        await _repo.AddOrderAsync(new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            State = OrderState.Open,
            CreatedAt = at,
            UpdatedAt = at,
        });
        await _repo.AddLineAsync(new OrderLine
        {
            Id = lineId,
            OrderId = orderId,
            ProductId = Guid.NewGuid(),
            Qty = 2,
            UnitPriceSnapshot = 4m,
            VatRateSnapshot = 21m,
            AddedAt = at,
            AddedByUserId = Guid.NewGuid(),
        });
        await _repo.AddPaymentAsync(new Payment
        {
            Id = paymentId,
            OrderId = orderId,
            AmountEur = 10m,
            Method = PaymentMethod.Stripe,
            Status = PaymentStatus.Pending,
            StripePaymentIntentId = "pi_1",
            ReceivedAt = at,
        });

        // Issuance reads the order — with the payment still Pending.
        var stale = await _repo.GetOrderWithLinesAsync(orderId);
        stale.Should().NotBeNull();

        // …and while Holded is being called, the webhook settles it.
        await _repo.UpdatePaymentStatusAsync(paymentId, PaymentStatus.Paid);

        stale.State = OrderState.InvoiceIssued;
        stale.Lines.Single().UnitPriceSnapshot = 5m;
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            HoldedDocId = "doc-1",
            HoldedDocNumber = "2026-0007",
            IssuedAt = at,
            IssuedByUserId = Guid.NewGuid(),
        };
        stale.IssuedInvoiceId = invoice.Id;
        await _repo.SaveIssuedInvoiceAsync(invoice, stale);

        var reloaded = await _repo.GetOrderWithLinesAsync(orderId);
        reloaded!.Payments.Single().Status.Should().Be(PaymentStatus.Paid);
        // The columns issuance does own still land.
        reloaded.State.Should().Be(OrderState.InvoiceIssued);
        reloaded.IssuedInvoiceId.Should().Be(invoice.Id);
        reloaded.Lines.Single().UnitPriceSnapshot.Should().Be(5m);
    }

    private static Product MakeProduct(int year, bool isActive, string name)
    {
        return new Product
        {
            Id = Guid.NewGuid(),
            Year = year,
            Name = name,
            Description = "desc",
            UnitPriceEur = 10m,
            VatRatePercent = 21m,
            OrderableUntil = new LocalDate(year, 12, 31),
            IsActive = isActive,
            CreatedAt = Instant.FromUtc(year, 1, 1, 0, 0),
            UpdatedAt = Instant.FromUtc(year, 1, 1, 0, 0)
        };
    }
}
