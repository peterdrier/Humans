using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Camps.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Contracts;
using Humans.Teams.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Humans.Store.Services;
using Humans.Stripe.Contracts;
using Humans.Base.Enums;
using Humans.Holded.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Store.Tests.Services;

public class SummaryAggregateTests
{
    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISettingsService _shifts = Substitute.For<ISettingsService>();
    private readonly IStripeService _stripe = Substitute.For<IStripeService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 3, 14, 12, 0));
    private readonly IHoldedService _holded = Substitute.For<IHoldedService>();
    private readonly Service _service;

    public SummaryAggregateTests()
    {
        var burn = BurnFixtures.Burn(year: 2026);
        _shifts.GetActiveEventSettings().Returns(burn);
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([burn]);
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _camps, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts, _stripe,
            new CatalogService(_repo, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), NullLogger<CatalogService>.Instance),
            new StoreEvents(_shifts, _clock), NullLogger<Service>.Instance);
    }

    [HumansFact]
    public async Task Summary_EmptyYear_IsEmpty()
    {
        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([]);

        var result = await _service.GetStoreSummaryAsync(null);

        result.Year.Should().Be(2026);
        result.ByCounterparty.Should().BeEmpty();
        result.ByItem.Should().BeEmpty();
        result.CrossTab.Products.Should().BeEmpty();
        result.CrossTab.Counterparties.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Summary_SingleLine_ProjectsToThreeViews()
    {
        var seasonId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([MakeCampInfo(seasonId, "Camp Alpha", "alpha")]);

        var product = new Product
        {
            Id = productId,
            Year = 2026,
            Name = "Tent",
            Description = "x",
            UnitPriceEur = 10m,
            VatRatePercent = 21m,
            DepositAmountEur = null,
            OrderableUntil = new LocalDate(2026, 12, 31),
            IsActive = true
        };
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([product]);

        var order = new Order
        {
            Id = orderId,
            CampSeasonId = seasonId,
            State = OrderState.Open,
            Lines =
            {
                new OrderLine
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ProductId = productId,
                    Qty = 3,
                    UnitPriceSnapshot = 10m,
                    VatRateSnapshot = 21m,
                    DepositAmountSnapshot = null
                }
            },
            Payments =
            {
                new Payment
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    AmountEur = 20m,
                    Method = PaymentMethod.Manual,
                    ReceivedAt = Instant.FromUtc(2026, 5, 1, 0, 0)
                }
            }
        };
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(seasonId)),
                Arg.Any<CancellationToken>())
            .Returns([order]);

        var result = await _service.GetStoreSummaryAsync(null);

        // By-counterparty
        result.ByCounterparty.Should().HaveCount(1);
        var camp = result.ByCounterparty[0];
        camp.OrderId.Should().Be(orderId);
        camp.CounterpartyName.Should().Be("Camp Alpha");
        camp.CounterpartyType.Should().Be(OrderCounterpartyType.Camp);
        camp.TotalDueEur.Should().Be(36.30m); // 3 * 10 + VAT 6.30
        camp.PaymentsTotalEur.Should().Be(20m);
        camp.BalanceEur.Should().Be(16.30m);

        // By-item
        result.ByItem.Should().HaveCount(1);
        result.ByItem[0].ProductId.Should().Be(productId);
        result.ByItem[0].TotalQty.Should().Be(3);
        result.ByItem[0].TotalRevenueEur.Should().Be(36.30m);

        // Cross-tab
        result.CrossTab.Products.Should().HaveCount(1);
        result.CrossTab.Products[0].TotalQty.Should().Be(3);
        result.CrossTab.Counterparties.Should().HaveCount(1);
        result.CrossTab.Counterparties[0].CounterpartyName.Should().Be("Camp Alpha");
        result.CrossTab.Counterparties[0].QtyByProduct[productId].Should().Be(3);
    }

    [HumansFact]
    public async Task Summary_ManyCamps_TotalsAreConsistent()
    {
        var (seasonA, seasonB) = (Guid.NewGuid(), Guid.NewGuid());
        var (productX, productY) = (Guid.NewGuid(), Guid.NewGuid());

        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([
                MakeCampInfo(seasonA, "Camp Alpha", "alpha"),
                MakeCampInfo(seasonB, "Camp Bravo", "bravo")
            ]);

        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([
            new Product
            {
                Id = productX, Year = 2026, Name = "X", Description = "x",
                UnitPriceEur = 5m, VatRatePercent = 0m, OrderableUntil = new LocalDate(2026, 12, 31), IsActive = true
            },
            new Product
            {
                Id = productY, Year = 2026, Name = "Y", Description = "y",
                UnitPriceEur = 7m, VatRatePercent = 0m, OrderableUntil = new LocalDate(2026, 12, 31), IsActive = true
            }
        ]);

        Order Order(Guid id, Guid season, params (Guid pid, int qty, decimal price)[] lines) =>
            new()
            {
                Id = id,
                CampSeasonId = season,
                State = OrderState.Open,
                Lines =
                [
                    .. lines.Select(l => new OrderLine
                    {
                        Id = Guid.NewGuid(),
                        OrderId = id,
                        ProductId = l.pid,
                        Qty = l.qty,
                        UnitPriceSnapshot = l.price,
                        VatRateSnapshot = 0m,
                        DepositAmountSnapshot = null
                    })
                ]
            };

        var orderA = Order(Guid.NewGuid(), seasonA, (productX, 2, 5m), (productY, 1, 7m));
        var orderB = Order(Guid.NewGuid(), seasonB, (productX, 4, 5m));

        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([orderA, orderB]);

        var result = await _service.GetStoreSummaryAsync(null);

        // By-item totals
        result.ByItem.Single(i => i.ProductId == productX).TotalQty.Should().Be(6);
        result.ByItem.Single(i => i.ProductId == productY).TotalQty.Should().Be(1);

        // Cross-tab column totals match by-item
        var colX = result.CrossTab.Products.Single(c => c.ProductId == productX);
        var colY = result.CrossTab.Products.Single(c => c.ProductId == productY);
        colX.TotalQty.Should().Be(6);
        colY.TotalQty.Should().Be(1);

        // Cross-tab row totals
        result.CrossTab.Counterparties.Single(r => string.Equals(r.CounterpartyName, "Camp Alpha", StringComparison.Ordinal)).QtyByProduct.Values.Sum().Should().Be(3);
        result.CrossTab.Counterparties.Single(r => string.Equals(r.CounterpartyName, "Camp Bravo", StringComparison.Ordinal)).QtyByProduct.Values.Sum().Should().Be(4);

        // Sum of all cells == sum of column totals
        var cellSum = result.CrossTab.Counterparties.Sum(r => r.QtyByProduct.Values.Sum());
        cellSum.Should().Be(result.CrossTab.Products.Sum(c => c.TotalQty));
    }

    [HumansFact]
    public async Task Summary_DeactivatedProductWithLines_StillAppears()
    {
        var seasonId = Guid.NewGuid();
        var deadProductId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([MakeCampInfo(seasonId, "Camp Z", "z")]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([
            new Product
            {
                Id = deadProductId, Year = 2026, Name = "Retired", Description = "x",
                UnitPriceEur = 1m, VatRatePercent = 0m, OrderableUntil = new LocalDate(2026, 12, 31), IsActive = false
            }
        ]);
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([
                new Order
                {
                    Id = orderId, CampSeasonId = seasonId, State = OrderState.Open,
                    Lines =
                    {
                        new OrderLine
                        {
                            Id = Guid.NewGuid(), OrderId = orderId, ProductId = deadProductId,
                            Qty = 2, UnitPriceSnapshot = 1m, VatRateSnapshot = 0m
                        }
                    }
                }
            ]);

        var result = await _service.GetStoreSummaryAsync(null);

        result.ByItem.Should().ContainSingle(i => i.ProductId == deadProductId && i.TotalQty == 2);
        result.CrossTab.Products.Should().ContainSingle(p => p.ProductId == deadProductId);
    }

    [HumansFact]
    public async Task Summary_ByCamp_BalanceReflectsPaidState()
    {
        // Three camps × three payment states. BalanceEur is what drives the
        // view's paid/partial/unpaid classification dropdown — keep it honest.
        var (seasonPaid, seasonPartial, seasonUnpaid) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (orderPaid, orderPartial, orderUnpaid) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var productId = Guid.NewGuid();

        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([
                MakeCampInfo(seasonPaid, "Paid", "p"),
                MakeCampInfo(seasonPartial, "Partial", "pa"),
                MakeCampInfo(seasonUnpaid, "Unpaid", "u")
            ]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([
            new Product
            {
                Id = productId, Year = 2026, Name = "P", Description = "x",
                UnitPriceEur = 10m, VatRatePercent = 0m, OrderableUntil = new LocalDate(2026, 12, 31), IsActive = true
            }
        ]);

        Order Order(Guid id, Guid season, int qty, decimal paid) =>
            new()
            {
                Id = id,
                CampSeasonId = season,
                State = OrderState.Open,
                Lines =
                {
                    new OrderLine
                    {
                        Id = Guid.NewGuid(), OrderId = id, ProductId = productId,
                        Qty = qty, UnitPriceSnapshot = 10m, VatRateSnapshot = 0m
                    }
                },
                Payments = paid == 0m
                    ? new List<Payment>()
                    : new List<Payment>
                    {
                        new()
                        {
                            Id = Guid.NewGuid(), OrderId = id, AmountEur = paid,
                            Method = PaymentMethod.Manual, ReceivedAt = Instant.FromUtc(2026, 5, 1, 0, 0)
                        }
                    }
            };

        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([
                Order(orderPaid, seasonPaid, qty: 2, paid: 20m), // due 20, paid 20  → balance  0  (paid)
                Order(orderPartial, seasonPartial, qty: 3, paid: 10m), // due 30, paid 10  → balance 20  (partial)
                Order(orderUnpaid, seasonUnpaid, qty: 1, paid: 0m) // due 10, paid  0  → balance 10  (unpaid)
            ]);

        var result = await _service.GetStoreSummaryAsync(null);

        var paidRow = result.ByCounterparty.Single(r => r.OrderId == orderPaid);
        paidRow.TotalDueEur.Should().Be(20m);
        paidRow.PaymentsTotalEur.Should().Be(20m);
        paidRow.BalanceEur.Should().Be(0m);

        var partialRow = result.ByCounterparty.Single(r => r.OrderId == orderPartial);
        partialRow.TotalDueEur.Should().Be(30m);
        partialRow.PaymentsTotalEur.Should().Be(10m);
        partialRow.BalanceEur.Should().Be(20m);

        var unpaidRow = result.ByCounterparty.Single(r => r.OrderId == orderUnpaid);
        unpaidRow.TotalDueEur.Should().Be(10m);
        unpaidRow.PaymentsTotalEur.Should().Be(0m);
        unpaidRow.BalanceEur.Should().Be(10m);
    }

    [HumansFact]
    public async Task Summary_OpenOrder_RepricesToCatalog()
    {
        var seasonId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([MakeCampInfo(seasonId, "Camp Alpha", "alpha")]);

        // Catalog price dropped to 8 after the line was added at 10.
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([
            new Product
            {
                Id = productId, Year = 2026, Name = "Tent", Description = "x",
                UnitPriceEur = 8m, VatRatePercent = 21m, OrderableUntil = new LocalDate(2026, 12, 31), IsActive = true
            }
        ]);

        var order = new Order
        {
            Id = orderId,
            CampSeasonId = seasonId,
            State = OrderState.Open,
            Lines =
            {
                new OrderLine
                {
                    Id = Guid.NewGuid(), OrderId = orderId, ProductId = productId,
                    Qty = 3, UnitPriceSnapshot = 10m, VatRateSnapshot = 21m
                }
            }
        };
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([order]);

        var result = await _service.GetStoreSummaryAsync(null);

        // 3 × 8 = 24.00 + 21% VAT 5.04 = 29.04 — the live total the order page
        // shows for an Open order, not the 36.30 the add-time snapshot would give.
        var row = result.ByCounterparty.Single();
        row.TotalDueEur.Should().Be(29.04m);
        row.BalanceEur.Should().Be(29.04m);
        result.ByItem.Single().TotalRevenueEur.Should().Be(29.04m);
    }

    [HumansFact]
    public async Task Summary_SeasonNotInYear_IsExcluded()
    {
        // The service filters by season too; the repo filter is the primary gate.
        var inYear = Guid.NewGuid();
        var outOfYear = Guid.NewGuid();
        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([MakeCampInfo(inYear, "InYear", "iy")]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([
                new Order { Id = Guid.NewGuid(), CampSeasonId = outOfYear, State = OrderState.Open }
            ]);

        var result = await _service.GetStoreSummaryAsync(null);

        result.ByCounterparty.Should().BeEmpty();
        result.CrossTab.Counterparties.Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Summary_QuantityAboveIntRange_IsPreserved(bool sameProduct)
    {
        var seasonId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var secondProductId = sameProduct ? productId : Guid.NewGuid();
        _camps.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([MakeCampInfo(seasonId, "Large order", "large")]);
        var products = new[] { productId, secondProductId }.Distinct().Select(id => new Product
        {
            Id = id,
            Year = 2026,
            Name = id.ToString(),
            UnitPriceEur = 1m,
            OrderableUntil = new LocalDate(2026, 12, 31),
            IsActive = true
        }).ToList();
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns(products);
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CampSeasonId = seasonId,
            State = OrderState.Open
        };
        foreach (var id in new[] { productId, secondProductId })
            order.Lines.Add(new OrderLine
            {
                Id = Guid.NewGuid(),
                OrderId = order.Id,
                ProductId = id,
                Qty = int.MaxValue,
                UnitPriceSnapshot = 1m
            });
        _repo.GetOrdersForCampSeasonsAsync(
            Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([order]);

        var result = await _service.GetStoreSummaryAsync(null);

        const long expected = 2L * int.MaxValue;
        result.ByItem.Sum(item => item.TotalQty).Should().Be(expected);
        result.CrossTab.Products.Sum(column => column.TotalQty).Should().Be(expected);
        var row = result.CrossTab.Counterparties.Should().ContainSingle().Subject;
        row.QtyByProduct.Values.Sum().Should().Be(expected);
        foreach (var product in products)
        {
            var quantity = sameProduct ? expected : int.MaxValue;
            result.ByItem.Single(item => item.ProductId == product.Id).TotalQty.Should().Be(quantity);
            result.CrossTab.Products.Single(column => column.ProductId == product.Id).TotalQty.Should().Be(quantity);
            row.QtyByProduct[product.Id].Should().Be(quantity);
        }
        result.ByCounterparty.Should().ContainSingle().Which.TotalDueEur.Should().Be(expected);
    }

    private static CampInfo MakeCampInfo(Guid seasonId, string name, string slug)
    {
        var campId = Guid.NewGuid();
        return new CampInfo(
            campId,
            slug,
            "camp@example.com",
            "+34600000000",
            IsSwissCamp: false,
            TimesAtNowhere: 0,
            Seasons:
            [
                new CampSeasonInfo(
                    seasonId, campId, 2026, null, name, string.Empty, string.Empty, [],
                    CampSeasonStatus.Active, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
                    0, null, null, null, 0, null, null)
            ]);
    }
}
