using Humans.Base.Authorization;
using Humans.Auth.Contracts;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Humans.Base.Extensions;
using Humans.Store.Controllers;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Camps.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Humans.Store.Services;
using Humans.Teams.Contracts;
using Humans.Store.Services.Dtos;
using Humans.Store.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Primitives;
using Humans.Stripe.Contracts;
using Humans.Base.Enums;
using Humans.Holded.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using NodaTime;
using NodaTime.Testing;
using NodaTime.Text;
using NSubstitute;
using Xunit;

namespace Humans.Store.Tests.Services;

public class ServiceTests
{
    private FakeCurrentUserContext Caller { get; } = new();
    private readonly ISystemRoleService _callerRoles = Substitute.For<ISystemRoleService>();

    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISettingsService _shifts = Substitute.For<ISettingsService>();
    private readonly EventSettingsInfo _burn = BurnFixtures.Burn(year: 2026, timeZoneId: "Europe/Madrid");
    private readonly IStripeService _stripeService = Substitute.For<IStripeService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 3, 14, 12, 0));
    private readonly IHoldedService _holded = Substitute.For<IHoldedService>();
    private readonly IHoldedWrite _holdedWrite = Substitute.For<IHoldedWrite>();
    private readonly CatalogService _catalog;
    private readonly Service _service;

    public ServiceTests()
    {
        _shifts.GetActiveEventSettings().Returns(_burn);
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([_burn]);
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _campService.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<CampInfo>());
        _catalog = new CatalogService(_repo, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<CatalogService>.Instance);
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts, _stripeService,
            _catalog, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller, _callerRoles), NullLogger<Service>.Instance);
    }

    [HumansFact]
    public async Task GetIndexDataAsync_NoLedCamps_ReturnsCatalogOnly()
    {
        var inactive = MakeProduct(name: "Retired tent");
        inactive.IsActive = false;
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([
                MakeProduct(name: "Tent"),
                inactive,
                MakeProduct(name: "Blanket")
            ]);

        var result = await MemberIndexAsync(Guid.NewGuid());

        result.Year.Should().Be(2026);
        result.Catalog.Select(p => p.Name).Should().Equal("Tent", "Blanket");
        result.Counterparties.Should().BeEmpty();
    }

    public enum IndexAudience { Lead, Privileged }

    [HumansTheory]
    [InlineData(IndexAudience.Lead)]
    [InlineData(IndexAudience.Privileged)]
    public async Task Index_EligibleSeasons_AllIncluded(IndexAudience audience)
    {
        var userId = Guid.NewGuid();
        var first = MakeCampInfo(Guid.NewGuid(), Guid.NewGuid(), "Spring", userId);
        var spring = first.Seasons[0];
        var autumn = MakeCampInfo(first.Id, Guid.NewGuid(), "Autumn", userId).Seasons[0];
        var unowned = MakeCampInfo(first.Id, Guid.NewGuid(), "Unowned", Guid.NewGuid()).Seasons[0];
        first = first with { Seasons = [spring, autumn, unowned] };
        var second = MakeCampInfo(Guid.NewGuid(), Guid.NewGuid(), "Second camp", userId);
        _campService.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([first, second]);
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IReadOnlyCollection<Guid>>().Select(id => new Order
            {
                Id = Guid.NewGuid(),
                CampSeasonId = id,
                Year = 2026
            }).ToList());

        var data = audience == IndexAudience.Privileged
            ? await _service.As(Caller, Guid.NewGuid()).GetIndexDataAsync()
            : await MemberIndexAsync(userId);

        Guid[] expected = audience == IndexAudience.Privileged
            ? [spring.Id, autumn.Id, unowned.Id, second.Seasons[0].Id]
            : [spring.Id, autumn.Id, second.Seasons[0].Id];
        data.Counterparties.Select(c => c.CounterpartyId).Should().BeEquivalentTo(expected);
        data.Counterparties.Should().OnlyContain(c => c.Orders.Count == 1
            && c.Orders[0].CampSeasonId == c.CounterpartyId);
    }

    [HumansFact]
    public async Task GetIndexDataAsync_CampOrders_PicksHighestBalance()
    {
        var userId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        _campService.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<CampInfo>
            {
                MakeCampInfo(campId, seasonId, "Camp Alpha", userId)
            });
        var product = MakeProduct(name: "Tent", price: 50m, vat: 0m);
        product.IsActive = false;
        var lowerBalanceId = Guid.NewGuid();
        var higherBalanceId = Guid.NewGuid();
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(new[] { seasonId })),
                Arg.Any<CancellationToken>())
            .Returns([
                new Order
                {
                    Id = lowerBalanceId, CampSeasonId = seasonId, Year = 2026,
                    Lines = { new() { Id = Guid.NewGuid(), ProductId = product.Id, Qty = 1, UnitPriceSnapshot = 1m } },
                    Payments = { new() { AmountEur = 45m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid } }
                },
                new Order
                {
                    Id = higherBalanceId, CampSeasonId = seasonId, Year = 2026,
                    Lines = { new() { Id = Guid.NewGuid(), ProductId = product.Id, Qty = 2, UnitPriceSnapshot = 1m } },
                    Payments = { new() { AmountEur = 20m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid } }
                }
            ]);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([product]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([product]);

        var result = await MemberIndexAsync(userId);

        var counterparty = result.Counterparties.Should().ContainSingle().Subject;
        counterparty.CounterpartyType.Should().Be(OrderCounterpartyType.Camp);
        counterparty.CounterpartyId.Should().Be(seasonId);
        counterparty.DisplayName.Should().Be("Camp Alpha");
        var order = counterparty.Orders.Should().ContainSingle().Subject;
        order.Id.Should().Be(higherBalanceId);
        order.CounterpartyDisplayName.Should().Be("Camp Alpha");
        order.BalanceEur.Should().Be(80m);
        order.Lines.Should().ContainSingle().Subject.ProductName.Should().Be("Tent");
        await _repo.Received(1).GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetOrderPageDataAsync_Order_HasCatalogWithState()
    {
        var campSeasonId = Guid.NewGuid();
        var order = new OrderDto(
            Id: Guid.NewGuid(),
            CampSeasonId: campSeasonId,
            TeamId: null,
            CounterpartyType: OrderCounterpartyType.Camp,
            CounterpartyDisplayName: "Camp Test",
            Year: 2025,
            State: OrderState.Open,
            CounterpartyName: null,
            CounterpartyVatId: null,
            CounterpartyAddress: null,
            CounterpartyCountryCode: null,
            CounterpartyEmail: null,
            IssuedInvoiceId: null,
            Lines: [],
            Payments: [],
            LinesSubtotalEur: 25m,
            VatTotalEur: 0m,
            DepositTotalEur: 0m,
            PaymentsTotalEur: 0m,
            BalanceEur: 25m,
            CreatedAt: default);
        _repo.GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2025), Arg.Any<CancellationToken>())
            .Returns([
                MakeProduct(name: "Tent", year: 2025),
                MakeProduct(name: "Blanket", year: 2025)
            ]);
        _stripeService.IsStoreCheckoutConfigured.Returns(true);

        var result = await _service.GetOrderPageDataAsync(order, canEdit: true, canPayAuthorized: true);

        result.Order.Should().BeSameAs(order);
        result.Catalog.Select(p => p.Name).Should().Equal("Tent", "Blanket");
        result.CanEdit.Should().BeTrue();
        result.CanPay.Should().BeTrue();
        result.IsStripeConfigured.Should().BeTrue();
        await _repo.Received(1).GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2025));
    }

    [HumansFact]
    public async Task GetActiveCatalogAsync_EmptyCatalog_ReturnsEmpty()
    {
        _repo.GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([]);

        var result = await _catalog.GetActiveCatalogAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetActiveCatalogAsync_Products_MappedToDtos()
    {
        var p = MakeProduct(name: "Tent", price: 50m, vat: 21m, deposit: 100m);
        _repo.GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([p]);

        var result = await _catalog.GetActiveCatalogAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        result.Should().HaveCount(1);
        result[0].Name.Should().Be("Tent");
        result[0].UnitPriceEur.Should().Be(50m);
        result[0].VatRatePercent.Should().Be(21m);
        result[0].DepositAmountEur.Should().Be(100m);
    }

    [HumansFact]
    public async Task GetActiveCatalogAsync_Products_KeepRepositoryOrder()
    {
        _repo.GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([
                MakeProduct(name: "Tent"),
                MakeProduct(name: "Cup"),
                MakeProduct(name: "Blanket")
            ]);

        var result = await _catalog.GetActiveCatalogAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        result.Select(p => p.Name).Should().Equal("Tent", "Cup", "Blanket");
    }

    [HumansFact]
    public async Task GetAllProductsForEventAsync_Products_KeepRepositoryOrder()
    {
        var activeTent = MakeProduct(name: "Tent");
        activeTent.IsActive = true;
        var inactiveBag = MakeProduct(name: "Bag");
        inactiveBag.IsActive = false;
        var activeCup = MakeProduct(name: "Cup");
        activeCup.IsActive = true;

        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([activeTent, inactiveBag, activeCup]);

        var result = await _catalog.GetAllProductsForEventAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        result.Select(p => p.Name).Should().Equal("Tent", "Bag", "Cup");
    }

    [HumansFact]
    public async Task GetOrderAsync_Missing_ReturnsNull()
    {
        _repo.GetOrderWithLinesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((Order?)null);

        var result = await _service.GetOrderAsync(Guid.NewGuid());

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetOrderAsync_Order_MappedWithBalance()
    {
        var product = MakeProduct(name: "Tent", price: 50m, vat: 21m);
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            State = OrderState.Open,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = product.Id, Qty = 1,
                        UnitPriceSnapshot = 50m, VatRateSnapshot = 21m }
            }
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<Product> { product });

        var result = await _service.GetOrderAsync(orderId);

        result.Should().NotBeNull();
        result.BalanceEur.Should().Be(60.50m);
        result.Lines[0].ProductName.Should().Be("Tent");
    }

    [HumansFact]
    public async Task GetOrderAsync_Payment_ReadsMethodName()
    {
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Payments = [new Payment { Id = Guid.NewGuid(), OrderId = orderId, AmountEur = 10m,
                Method = PaymentMethod.Stripe, MethodName = PaymentMethod.BankTransfer }],
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.GetOrderAsync(orderId);

        result!.Payments.Should().ContainSingle().Which.Method.Should().Be(PaymentMethod.BankTransfer);
    }

    [HumansTheory]
    [InlineData(2026)]
    [InlineData(2025)]
    [InlineData(0)]
    public async Task GetOrderAsync_OpenOrder_UsesCatalogPrice(int orderYear)
    {
        // Line was added at €50/21%; the catalog price has since dropped to €40/10%.
        var catalogYear = orderYear == 0 ? 2026 : orderYear;
        var product = MakeProduct(name: "Tent", price: 50m, vat: 21m, year: catalogYear);
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = orderYear,
            State = OrderState.Open,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = product.Id, Qty = 1,
                        UnitPriceSnapshot = 50m, VatRateSnapshot = 21m }
            }
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<Product> { product });
        var repriced = MakeProduct(name: "Tent", price: 40m, vat: 10m, year: catalogYear);
        repriced.Id = product.Id;
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == catalogYear), Arg.Any<CancellationToken>())
            .Returns(new List<Product> { repriced });

        var result = await _service.GetOrderAsync(orderId);

        result!.Lines[0].EffectiveUnitPrice.Should().Be(40m);
        result.Lines[0].EffectiveVatRate.Should().Be(10m);
        result.BalanceEur.Should().Be(44m); // 40 + 10% VAT
    }

    [HumansFact]
    public async Task GetOrderAsync_IssuedOrder_KeepsSnapshotPrice()
    {
        // After invoicing, later catalog price changes must not move the order.
        var product = MakeProduct(name: "Tent", price: 50m, vat: 21m);
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            State = OrderState.InvoiceIssued,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = product.Id, Qty = 1,
                        UnitPriceSnapshot = 50m, VatRateSnapshot = 21m }
            }
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<Product> { product });
        var repriced = MakeProduct(name: "Tent", price: 40m, vat: 10m);
        repriced.Id = product.Id;
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns(new List<Product> { repriced });

        var result = await _service.GetOrderAsync(orderId);

        result!.Lines[0].EffectiveUnitPrice.Should().Be(50m); // snapshot, not current 40
        result.BalanceEur.Should().Be(60.50m);
    }

    [HumansFact]
    public async Task GetOrderAsync_LegacyYear_IsNotRepaired()
    {
        var orderId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = seasonId,
            Year = 0,
            State = OrderState.Open,
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(MakeCampSeasonInfo(seasonId, "Camp Alpha", 2025));

        var result = await _service.GetOrderAsync(orderId);

        result!.Year.Should().Be(0);
        await _repo.DidNotReceive().UpdateOrderAsync(
            Arg.Any<Order>(),
            Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetOrderYearRepairReportAsync_Rows_ListsResolvedOrNot()
    {
        var resolvedOrderId = Guid.NewGuid();
        var resolvedSeasonId = Guid.NewGuid();
        var missingOrderId = Guid.NewGuid();
        var missingSeasonId = Guid.NewGuid();
        _repo.GetOrdersWithMissingYearAsync(Arg.Any<CancellationToken>()).Returns([
            new Order { Id = resolvedOrderId, CampSeasonId = resolvedSeasonId, Year = 0 },
            new Order { Id = missingOrderId, CampSeasonId = missingSeasonId, Year = 0 },
        ]);
        _campService.GetCampSeasonByIdAsync(resolvedSeasonId, Arg.Any<CancellationToken>())
            .Returns(MakeCampSeasonInfo(resolvedSeasonId, "Camp Alpha", 2025));
        _campService.GetCampSeasonByIdAsync(missingSeasonId, Arg.Any<CancellationToken>())
            .Returns((CampSeasonInfo?)null);

        var report = await _service.GetOrderYearRepairReportAsync();

        report.Rows.Should().HaveCount(2);
        report.ResolvableCount.Should().Be(1);
        report.Rows.Should().Contain(row => row.OrderId == resolvedOrderId
            && row.CampName == "Camp Alpha"
            && row.ResolvedYear == 2025);
        report.Rows.Should().Contain(row => row.OrderId == missingOrderId
            && row.ResolvedYear == null);
        await _repo.DidNotReceive().UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RepairOrderYearsAsync_ResolvableRows_UpdatedWithAudit()
    {
        var actorId = Guid.NewGuid();
        var firstOrderId = Guid.NewGuid();
        var firstSeasonId = Guid.NewGuid();
        var secondOrderId = Guid.NewGuid();
        var secondSeasonId = Guid.NewGuid();
        var unresolvedOrderId = Guid.NewGuid();
        var unresolvedSeasonId = Guid.NewGuid();
        _repo.GetOrdersWithMissingYearAsync(Arg.Any<CancellationToken>()).Returns([
            new Order { Id = firstOrderId, CampSeasonId = firstSeasonId, Year = 0 },
            new Order { Id = secondOrderId, CampSeasonId = secondSeasonId, Year = 0 },
            new Order { Id = unresolvedOrderId, CampSeasonId = unresolvedSeasonId, Year = 0 },
        ]);
        _campService.GetCampSeasonByIdAsync(firstSeasonId, Arg.Any<CancellationToken>())
            .Returns(MakeCampSeasonInfo(firstSeasonId, "Camp Alpha", 2025));
        _campService.GetCampSeasonByIdAsync(secondSeasonId, Arg.Any<CancellationToken>())
            .Returns(MakeCampSeasonInfo(secondSeasonId, "Camp Beta", 2026));
        _campService.GetCampSeasonByIdAsync(unresolvedSeasonId, Arg.Any<CancellationToken>())
            .Returns((CampSeasonInfo?)null);

        var repaired = await _service.As(Caller, actorId).RepairOrderYearsAsync();

        repaired.Should().Be(2);
        await _repo.Received(1).UpdateOrderAsync(
            Arg.Is<Order>(order => order.Id == firstOrderId && order.Year == 2025),
            Arg.Any<CancellationToken>());
        await _repo.Received(1).UpdateOrderAsync(
            Arg.Is<Order>(order => order.Id == secondOrderId && order.Year == 2026),
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateOrderAsync(
            Arg.Is<Order>(order => order.Id == unresolvedOrderId),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderYearBackfilled,
            StoreAuditSubjectTypes.Order,
            firstOrderId,
            Arg.Any<string>(),
            actorId,
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderYearBackfilled,
            StoreAuditSubjectTypes.Order,
            secondOrderId,
            Arg.Any<string>(),
            actorId,
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RepairOrderYearsAsync_NoCandidates_IsNoop()
    {
        var orderId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        _repo.GetOrdersWithMissingYearAsync(Arg.Any<CancellationToken>())
            .Returns(
                [new Order { Id = orderId, CampSeasonId = seasonId, Year = 0 }],
                []);
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(MakeCampSeasonInfo(seasonId, "Camp Alpha", 2025));

        var first = await _service.As(Caller, Guid.NewGuid()).RepairOrderYearsAsync();
        var second = await _service.As(Caller, Guid.NewGuid()).RepairOrderYearsAsync();

        first.Should().Be(1);
        second.Should().Be(0);
        await _repo.Received(1).UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateOrderAsync_Order_SavedOpenWithAudit()
    {
        var campSeasonId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        Order? captured = null;
        await _repo.AddOrderAsync(Arg.Do<Order>(o => captured = o), Arg.Any<CancellationToken>());
        _campService.GetCampSeasonByIdAsync(campSeasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(campSeasonId, Guid.NewGuid(), 2026, null,
                "Camp X", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
                YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null)
            { EventSettingsId = _burn.Id });

        var creation = await _service.As(Caller, actor).CreateOrderAsync(campSeasonId);
        creation.Succeeded.Should().BeTrue();
        creation.ErrorKey.Should().BeNull();
        var orderId = creation.CreatedId!.Value;

        captured.Should().NotBeNull();
        captured!.Id.Should().Be(orderId);
        captured.CampSeasonId.Should().Be(campSeasonId);
        captured.EventSettingsId.Should().Be(_burn.Id);
        captured.State.Should().Be(OrderState.Open);
        captured.StateName.Should().Be(OrderState.Open);
        captured.CreatedAt.Should().Be(_clock.GetCurrentInstant());
        captured.UpdatedAt.Should().Be(_clock.GetCurrentInstant());

        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderCreated, StoreAuditSubjectTypes.Order, orderId,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SaveProduct_UnknownEvent_IsRefused()
    {
        var result = await _catalog.As(Caller, Guid.NewGuid()).SaveProductWithResultAsync(
            new ProductSaveRequest(null, Guid.NewGuid(), "Tent", null, 50m, 21m, null, "2026-08-01", true, null));

        result.Succeeded.Should().BeFalse();
        result.ErrorField.Should().Be(nameof(ProductSaveRequest.EventSettingsId));
        await _repo.DidNotReceiveWithAnyArgs().AddProductAsync(default!, default);
    }

    [HumansFact]
    public async Task SaveProduct_ChosenEvent_IsStamped()
    {
        var next = BurnFixtures.Burn(year: 2027);
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([_burn, next]);
        Product? captured = null;
        await _repo.AddProductAsync(Arg.Do<Product>(p => captured = p), Arg.Any<CancellationToken>());

        await _catalog.As(Caller, Guid.NewGuid()).SaveProductWithResultAsync(
            new ProductSaveRequest(null, next.Id, "Tent", null, 50m, 21m, null, "2027-08-01", true, null));

        captured!.EventSettingsId.Should().Be(next.Id);
        captured.Year.Should().Be(2027);
    }

    [HumansTheory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void SameEvent_StampedOnBothSides_ComparesIds(bool productStamped, bool orderStamped, bool expected)
    {
        var product = MakeProduct();
        product.EventSettingsId = productStamped ? Guid.NewGuid() : null;
        var order = new Order { Year = product.Year, EventSettingsId = orderStamped ? Guid.NewGuid() : null };

        Service.SameEvent(product, order).Should().Be(expected);
    }

    [HumansFact]
    public async Task EventIdPlan_SeveralEvents_PicksEarliestLiveOne()
    {
        var early = BurnFixtures.Burn(year: 2025, gateOpeningDate: new LocalDate(2025, 5, 1));
        var late = BurnFixtures.Burn(year: 2025, gateOpeningDate: new LocalDate(2025, 9, 1));
        var deleted = BurnFixtures.Burn(year: 2025, gateOpeningDate: new LocalDate(2025, 1, 1)) with { Status = EventSettingsStatus.Deleted };
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([late, deleted, early]);
        _repo.GetUnstampedCountsAsync(Arg.Any<CancellationToken>()).Returns([(2025, 3, 2), (2019, 1, 0)]);

        var plan = await _service.GetEventIdPlanAsync();

        plan.Should().ContainSingle().Which.Should().Be((2025, 3, 2, early));
    }

    [HumansFact]
    public async Task CreateOrder_MissingSeason_IsRefused()
    {
        var result = await _service.As(Caller, Guid.NewGuid()).CreateOrderAsync(Guid.NewGuid());
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_CampSeasonMissing");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateOrder_DependencyFault_Propagates(bool team)
    {
        var id = Guid.NewGuid();
        var failure = new InvalidOperationException("Private lookup diagnostic");
        _teams.GetTeamAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromException<TeamInfo?>(failure));
        _campService.GetCampSeasonByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromException<CampSeasonInfo?>(failure));
        Func<Task> action = async () =>
        {
            if (team) await _service.As(Caller, Guid.NewGuid()).CreateTeamOrderAsync(id);
            else await _service.As(Caller, Guid.NewGuid()).CreateOrderAsync(id);
        };
        (await Assert.ThrowsAsync<InvalidOperationException>(action)).Should().BeSameAs(failure);
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AddLineAsync_NonPositiveQty_IsRejected()
    {
        foreach (var qty in new[] { 0, -3 })
        {
            var result = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(Guid.NewGuid(), Guid.NewGuid(), qty);
            result.Succeeded.Should().BeFalse();
            result.ErrorKey.Should().Be("Store_QuantityPositive");
        }
        await _repo.DidNotReceive().AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AddLineAsync_OrderNotOpen_IsRejected()
    {
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, State = OrderState.InvoiceIssued });

        var rejection = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(orderId, productId, 1);
        rejection.Succeeded.Should().BeFalse();
        rejection.ErrorKey.Should().Be("Store_OrderLinesFrozen");
        await _repo.DidNotReceive().AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("order", "Store_OrderMissing")]
    [InlineData("product", "Store_ProductMissing")]
    [InlineData("inactive", "Store_ProductInactive")]
    public async Task AddLine_Refusal_LogsWithoutException(string missing, string expectedKey)
    {
        var order = new Order { Id = Guid.NewGuid(), Year = 2026, State = OrderState.Open };
        var product = MakeProduct();
        product.IsActive = !string.Equals(missing, "inactive", StringComparison.Ordinal);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(string.Equals(missing, "order", StringComparison.Ordinal) ? null : order);
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(string.Equals(missing, "product", StringComparison.Ordinal) ? null : product);
        var logger = Substitute.For<ILogger<Service>>();
        var service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts, _stripeService,
            _catalog, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), logger);

        var result = await service.As(Caller, Guid.NewGuid()).AddLineAsync(order.Id, product.Id, 1);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be(expectedKey);
        await _repo.DidNotReceive().AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
        logger.ReceivedCalls().Should().ContainSingle(call => call.GetMethodInfo().Name == "Log"
            && (LogLevel)call.GetArguments()[0]! == LogLevel.Warning && call.GetArguments()[3] == null);
    }

    [HumansFact]
    public async Task AddLineAsync_PastDeadline_NotedInAudit()
    {
        // The deadline gate is authorization (OrderAuthorizationHandler) — the
        // service is auth-free and only annotates the audit trail.
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var product = MakeProduct(orderableUntil: new LocalDate(2026, 1, 1));
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, Year = 2026, State = OrderState.Open });
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);
        // _clock = 2026-03-14, so 2026-01-01 is past.

        await _service.As(Caller, actor).AddLineAsync(orderId, product.Id, 1);

        await _repo.Received(1).AddLineAsync(
            Arg.Is<OrderLine>(l => l.OrderId == orderId && l.ProductId == product.Id),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreLineAdded, StoreAuditSubjectTypes.OrderLine, Arg.Any<Guid>(),
            Arg.Is<string>(d => d.Contains("past order deadline")), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddLineAsync_Product_SnapshotsPriceWithAudit()
    {
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var product = MakeProduct(price: 75m, vat: 10m, deposit: 50m,
            orderableUntil: new LocalDate(2026, 12, 31));
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, Year = 2026, State = OrderState.Open });
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);

        OrderLine? captured = null;
        await _repo.AddLineAsync(Arg.Do<OrderLine>(l => captured = l), Arg.Any<CancellationToken>());

        await _service.As(Caller, actor).AddLineAsync(orderId, product.Id, 3);

        captured.Should().NotBeNull();
        captured!.OrderId.Should().Be(orderId);
        captured.ProductId.Should().Be(product.Id);
        captured.Qty.Should().Be(3);
        captured.UnitPriceSnapshot.Should().Be(75m);
        captured.VatRateSnapshot.Should().Be(10m);
        captured.DepositAmountSnapshot.Should().Be(50m);
        captured.AddedByUserId.Should().Be(actor);
        captured.AddedAt.Should().Be(_clock.GetCurrentInstant());

        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreLineAdded, StoreAuditSubjectTypes.OrderLine, captured.Id,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData("Catalog", false, false)]
    [InlineData("Catalog", false, true)]
    [InlineData("Catalog", true, false)]
    [InlineData("Catalog", true, true)]
    [InlineData("AddLine", false, false)]
    [InlineData("AddLine", false, true)]
    [InlineData("AddLine", true, false)]
    [InlineData("AddLine", true, true)]
    [InlineData("RemoveLine", false, false)]
    [InlineData("RemoveLine", false, true)]
    [InlineData("RemoveLine", true, false)]
    [InlineData("RemoveLine", true, true)]
    [InlineData("Counterparty", false, false)]
    [InlineData("Counterparty", false, true)]
    [InlineData("Counterparty", true, false)]
    [InlineData("Counterparty", true, true)]
    public async Task MutationResults_DoNotExposePersistenceFailures(string operation, bool argumentError, bool lookupFailure)
    {
        Exception failure = argumentError ? new ArgumentException("Private persistence diagnostic", nameof(operation))
            : new InvalidOperationException("Private persistence diagnostic");
        var order = new Order { Id = Guid.NewGuid(), Year = 2026, State = OrderState.Open };
        var product = MakeProduct();
        var lineId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(_ => lookupFailure
            ? Task.FromException<Order?>(failure) : Task.FromResult<Order?>(order));
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(_ =>
            lookupFailure && string.Equals(operation, "Catalog", StringComparison.Ordinal)
                ? Task.FromException<Product?>(failure) : Task.FromResult<Product?>(product));
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>()).Returns(_ => lookupFailure
            ? Task.FromException<LineContext?>(failure)
            : Task.FromResult<LineContext?>(new LineContext(order.Id, null, null, OrderState.Open, product.OrderableUntil, "Ice", 1, 10m)));
        _repo.UpdateProductAsync(product, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _repo.AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _repo.RemoveLineAsync(lineId, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _repo.UpdateOrderAsync(order, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        var serviceLogger = Substitute.For<ILogger<Service>>();
        var catalogLogger = Substitute.For<ILogger<CatalogService>>();
        var catalog = new CatalogService(_repo, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), catalogLogger);
        var service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts, _stripeService,
            catalog, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), serviceLogger);
        var isCatalog = string.Equals(operation, "Catalog", StringComparison.Ordinal);
        ILogger logger = isCatalog ? catalogLogger : serviceLogger;
        bool succeeded;
        string? error;
        if (isCatalog)
        {
            var result = await catalog.As(Caller, Guid.NewGuid()).SaveProductWithResultAsync(new ProductSaveRequest(product.Id, _burn.Id,
                "Tent", null, 50m, 21m, null, "2026-08-01", true, null));
            succeeded = result.Succeeded;
            error = result.ErrorMessage;
        }
        else
        {
            Func<Task> action = async () =>
            {
                _ = operation switch
                {
                    "AddLine" => await service.As(Caller, Guid.NewGuid()).AddLineAsync(order.Id, product.Id, 1),
                    "RemoveLine" => await service.As(Caller, Guid.NewGuid()).RemoveLineAsync(order.Id, lineId),
                    _ => await service.As(Caller, Guid.NewGuid()).UpdateCounterpartyAsync(order.Id,
                        new OrderCounterpartyInput("Acme", null, null, null, null))
                };
            };
            (await Assert.ThrowsAsync(failure.GetType(), action)).Should().BeSameAs(failure);
            logger.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == "Log"
                && (LogLevel)call.GetArguments()[0]! == LogLevel.Warning);
            return;
        }

        succeeded.Should().BeFalse();
        error.Should().BeNull("the controller already owns the localized fallback");
        logger.ReceivedCalls().Should().ContainSingle(call => call.GetMethodInfo().Name == "Log"
            && (LogLevel)call.GetArguments()[0]! == LogLevel.Error
            && ReferenceEquals(call.GetArguments()[3], failure));
    }

    [HumansFact]
    public async Task AddLineAsync_ProductFromOtherYear_IsRefused()
    {
        var order = new Order { Id = Guid.NewGuid(), Year = 2025, State = OrderState.Open };
        var product = MakeProduct(year: 2026);
        _repo.GetOrderByIdAsync(order.Id).Returns(order);
        _repo.GetProductByIdAsync(product.Id).Returns(product);

        var result = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(order.Id, product.Id, 1);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_ProductYearMismatch");
        await _repo.DidNotReceive().AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddLineAsync_UnresolvedLegacyYear_IsRefused(bool campOrder)
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            Year = 0,
            State = OrderState.Open,
            CampSeasonId = campOrder ? Guid.NewGuid() : null,
            TeamId = campOrder ? null : Guid.NewGuid(),
        };
        _repo.GetOrderByIdAsync(order.Id).Returns(order);
        var product = MakeProduct();
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);

        var result = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(order.Id, product.Id, 1);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_OrderYearUnresolved");
        await _repo.DidNotReceive().AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AddLineAsync_ValidationError_ReturnsFailure()
    {
        var result = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(
            Guid.NewGuid(), Guid.NewGuid(), 0);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_QuantityPositive");
    }

    [HumansFact]
    public async Task AddLineAsync_LineAdded_ReturnsSuccess()
    {
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var product = MakeProduct(orderableUntil: new LocalDate(2026, 12, 31));
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, Year = 2026, State = OrderState.Open });
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);

        var result = await _service.As(Caller, actor).AddLineAsync(orderId, product.Id, 2);

        result.Succeeded.Should().BeTrue();
        result.ErrorKey.Should().BeNull();
        await _repo.Received(1).AddLineAsync(
            Arg.Is<OrderLine>(l => l.OrderId == orderId && l.ProductId == product.Id && l.Qty == 2),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RemoveLineAsync_LineNotInOrder_IsRejected()
    {
        var lineId = Guid.NewGuid();
        var actualOrderId = Guid.NewGuid();
        var routeOrderId = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns(new LineContext(
                actualOrderId, null, null, OrderState.Open, new LocalDate(2026, 12, 31), "Ice", 1, 10m));

        var rejection = await _service.As(Caller, Guid.NewGuid()).RemoveLineAsync(routeOrderId, lineId);
        rejection.Succeeded.Should().BeFalse();
        rejection.ErrorKey.Should().Be("Store_LineWrongOrder");
        await _repo.DidNotReceive().RemoveLineAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RemoveLineAsync_OrderNotOpen_IsRejected()
    {
        var lineId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns(new LineContext(
                orderId, null, null, OrderState.InvoiceIssued, new LocalDate(2026, 12, 31), "Ice", 1, 10m));

        var rejection = await _service.As(Caller, Guid.NewGuid()).RemoveLineAsync(orderId, lineId);
        rejection.Succeeded.Should().BeFalse();
        rejection.ErrorKey.Should().Be("Store_OrderLinesFrozen");
        await _repo.DidNotReceive().RemoveLineAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RemoveLineAsync_PastDeadline_NotedInAudit()
    {
        // The deadline gate is authorization (OrderAuthorizationHandler) — the
        // service is auth-free and only annotates the audit trail.
        var lineId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns(new LineContext(
                orderId, null, null, OrderState.Open, new LocalDate(2026, 1, 1), "Ice", 3, 10m));

        await _service.As(Caller, actor).RemoveLineAsync(orderId, lineId);

        await _repo.Received(1).RemoveLineAsync(lineId, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreLineRemoved, StoreAuditSubjectTypes.OrderLine, lineId,
            Arg.Is<string>(d => d.Contains("past order deadline") && d.StartsWith("Removed 3 × 'Ice'", StringComparison.Ordinal)),
            actor, orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task RemoveLineAsync_Line_RemovedWithAudit()
    {
        var lineId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns(new LineContext(
                orderId, null, null, OrderState.Open, new LocalDate(2026, 12, 31), "Ice", 1, 10m));

        await _service.As(Caller, actor).RemoveLineAsync(orderId, lineId);

        await _repo.Received(1).RemoveLineAsync(lineId, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreLineRemoved, StoreAuditSubjectTypes.OrderLine, lineId,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RemoveLineAsync_Rejection_ReturnsFailure()
    {
        var lineId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns((LineContext?)null);

        var result = await _service.As(Caller, Guid.NewGuid()).RemoveLineAsync(orderId, lineId);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_LineMissing");
    }

    [HumansFact]
    public async Task RemoveLineAsync_LineRemoved_ReturnsSuccess()
    {
        var lineId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetLineAsync(lineId, Arg.Any<CancellationToken>())
            .Returns(new LineContext(
                orderId, null, null, OrderState.Open, new LocalDate(2026, 12, 31), "Ice", 1, 10m));

        var result = await _service.As(Caller, actor).RemoveLineAsync(orderId, lineId);

        result.Succeeded.Should().BeTrue();
        result.ErrorKey.Should().BeNull();
        await _repo.Received(1).RemoveLineAsync(lineId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateCounterpartyAsync_IssuedOrder_StillUpdates()
    {
        // Per Store invariant: counterparty edits while issued are gated by the
        // auth handler (camp-lead denied, FinanceAdmin allowed). The service
        // itself is auth-free and must not state-gate this path.
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var order = new Order { Id = orderId, State = OrderState.InvoiceIssued };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        await _service.As(Caller, actor).UpdateCounterpartyAsync(
            orderId,
            new OrderCounterpartyInput("Acme", null, null, null, null));

        order.CounterpartyName.Should().Be("Acme");
        await _repo.Received(1).UpdateOrderAsync(order, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateCounterpartyAsync_Fields_UpdatedWithAudit()
    {
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var order = new Order { Id = orderId, State = OrderState.Open };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        await _service.As(Caller, actor).UpdateCounterpartyAsync(
            orderId,
            new OrderCounterpartyInput("Acme", "ESB12345678", "1 St", "ES", "ops@acme.test"));

        order.CounterpartyName.Should().Be("Acme");
        order.CounterpartyVatId.Should().Be("ESB12345678");
        order.CounterpartyAddress.Should().Be("1 St");
        order.CounterpartyCountryCode.Should().Be("ES");
        order.CounterpartyEmail.Should().Be("ops@acme.test");
        order.UpdatedAt.Should().Be(_clock.GetCurrentInstant());

        await _repo.Received(1).UpdateOrderAsync(order, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreCounterpartyEdited, StoreAuditSubjectTypes.Order, orderId,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData("Name", 200, false)]
    [InlineData("Name", 200, true)]
    [InlineData("VatId", 50, false)]
    [InlineData("VatId", 50, true)]
    [InlineData("Address", 500, false)]
    [InlineData("Address", 500, true)]
    [InlineData("CountryCode", 2, false)]
    [InlineData("CountryCode", 2, true)]
    [InlineData("Email", 320, false)]
    [InlineData("Email", 320, true)]
    public async Task UpdateCounterpartyAsync_OverlongFields_AreRejected(
        string field, int maximum, bool oversized)
    {
        var before = new OrderCounterpartyInput("Before", "Old VAT", "Old address", "ES", "old@example.org");
        var originalTime = _clock.GetCurrentInstant() - Duration.FromDays(1);
        var order = new Order
        {
            Id = Guid.NewGuid(),
            State = OrderState.Open,
            UpdatedAt = originalTime,
            CounterpartyName = before.Name,
            CounterpartyVatId = before.VatId,
            CounterpartyAddress = before.Address,
            CounterpartyCountryCode = before.CountryCode,
            CounterpartyEmail = before.Email
        };
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        var value = new string('x', maximum + (oversized ? 1 : 0));
        var input = new OrderCounterpartyInput("After", "New VAT", "New address", "DE", "new@example.org");
        input = field switch
        {
            "Name" => input with { Name = value },
            "VatId" => input with { VatId = value },
            "Address" => input with { Address = value },
            "CountryCode" => input with { CountryCode = value },
            _ => input with { Email = value }
        };

        var result = await _service.As(Caller, Guid.NewGuid()).UpdateCounterpartyAsync(order.Id, input);

        var actual = new OrderCounterpartyInput(order.CounterpartyName, order.CounterpartyVatId,
            order.CounterpartyAddress, order.CounterpartyCountryCode, order.CounterpartyEmail);
        if (oversized)
        {
            result.Succeeded.Should().BeFalse();
            result.ErrorKey.Should().Be("Store_CounterpartyTooLong");
            actual.Should().Be(before);
            order.UpdatedAt.Should().Be(originalTime);
            await _repo.DidNotReceive().UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Succeeded.Should().BeTrue();
            actual.Should().Be(input);
            await _repo.Received(1).UpdateOrderAsync(order, Arg.Any<CancellationToken>());
        }
    }

    [HumansFact]
    public async Task UpdateCounterpartyAsync_Rejection_ReturnsFailure()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns((Order?)null);

        var result = await _service.As(Caller, Guid.NewGuid()).UpdateCounterpartyAsync(
            orderId,
            new OrderCounterpartyInput("Acme", null, null, null, null));

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_OrderMissing");
    }

    [HumansFact]
    public async Task UpdateCounterpartyAsync_Updated_ReturnsSuccess()
    {
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var order = new Order { Id = orderId, State = OrderState.Open };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, actor).UpdateCounterpartyAsync(
            orderId,
            new OrderCounterpartyInput("Acme", null, null, null, null));

        result.Succeeded.Should().BeTrue();
        result.ErrorKey.Should().BeNull();
        order.CounterpartyName.Should().Be("Acme");
        await _repo.Received(1).UpdateOrderAsync(order, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateProductAsync_Product_SavedWithAudit()
    {
        var actor = Guid.NewGuid();
        Product? captured = null;
        await _repo.AddProductAsync(Arg.Do<Product>(p => captured = p), Arg.Any<CancellationToken>());

        _holded.GetChartAsync(Arg.Any<CancellationToken>())
            .Returns([new HoldedChartAccountInfo(75900002, "Hielo", null, Archived: false, 0m)]);
        var draft = new ProductDto(
            Guid.Empty, 2026, "  Tent  ", "Big tent", 50m, 21m, 100m,
            new LocalDate(2026, 8, 1), IsActive: true, HoldedRevenueAccountNum: 75900002);

        var result = await _catalog.As(Caller, actor).CreateProductAsync(draft);
        result.Succeeded.Should().BeTrue();

        captured.Should().NotBeNull();
        var newId = captured!.Id;
        captured.Year.Should().Be(2026);
        captured.Name.Should().Be("Tent");
        captured.HoldedRevenueAccountNum.Should().Be(75900002);
        captured.Description.Should().Be("Big tent");
        captured.UnitPriceEur.Should().Be(50m);
        captured.VatRatePercent.Should().Be(21m);
        captured.DepositAmountEur.Should().Be(100m);
        captured.OrderableUntil.Should().Be(new LocalDate(2026, 8, 1));
        captured.IsActive.Should().BeTrue();
        captured.CreatedAt.Should().Be(_clock.GetCurrentInstant());
        captured.UpdatedAt.Should().Be(_clock.GetCurrentInstant());

        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreProductCreated, StoreAuditSubjectTypes.Product, newId,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CreateProductAsync_EmptyName_IsRejected()
    {
        var draft = new ProductDto(
            Guid.Empty, 2026, "   ", "", 10m, 21m, null,
            new LocalDate(2026, 8, 1), IsActive: true);

        var result = await _catalog.As(Caller, Guid.NewGuid()).CreateProductAsync(draft);
        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Product name is required");
        await _repo.DidNotReceive().AddProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateProductAsync_NegativePrice_IsRejected()
    {
        var draft = new ProductDto(
            Guid.Empty, 2026, "Tent", "", -1m, 21m, null,
            new LocalDate(2026, 8, 1), IsActive: true);

        var result = await _catalog.As(Caller, Guid.NewGuid()).CreateProductAsync(draft);
        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("Unit price cannot be negative");
        await _repo.DidNotReceive().AddProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateProductAsync_NegativeVat_IsRejected()
    {
        var draft = new ProductDto(
            Guid.Empty, 2026, "Tent", "", 10m, -1m, null,
            new LocalDate(2026, 8, 1), IsActive: true);

        var result = await _catalog.As(Caller, Guid.NewGuid()).CreateProductAsync(draft);
        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Be("VAT rate cannot be negative");
        await _repo.DidNotReceive().AddProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, "price", "0.001")]
    [InlineData(true, "price", "0.001")]
    [InlineData(false, "vat", "21.005")]
    [InlineData(true, "vat", "21.005")]
    [InlineData(false, "deposit", "0.001")]
    [InlineData(true, "deposit", "0.001")]
    [InlineData(false, "price", "10000000000")]
    [InlineData(true, "price", "10000000000")]
    [InlineData(false, "vat", "1000")]
    [InlineData(true, "vat", "1000")]
    [InlineData(false, "deposit", "10000000000")]
    [InlineData(true, "deposit", "10000000000")]
    public async Task CatalogMoney_InexactValues_AreRejected(bool editing, string field, string text)
    {
        var amount = decimal.Parse(text, CultureInfo.InvariantCulture);
        var product = MakeProduct();
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);
        var request = new ProductSaveRequest(editing ? product.Id : null, _burn.Id, "Product", "",
            field is "price" ? amount : 10m,
            field is "vat" ? amount : 21m,
            field is "deposit" ? amount : null,
            "2026-08-01", true, null);

        var result = await _catalog.As(Caller, Guid.NewGuid()).SaveProductWithResultAsync(request);

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("decimal places");
        await _repo.DidNotReceive().AddProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
        product.UnitPriceEur.Should().Be(10m);
        product.VatRatePercent.Should().Be(21m);
        product.DepositAmountEur.Should().BeNull();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("0", "0", null)]
    [InlineData("0.0100", "21.0000", "0.0000")]
    [InlineData("9999999999.99", "999.99", "9999999999.99")]
    public async Task CatalogMoney_StorageBoundaries_AreAccepted(string price, string vat, string? deposit)
    {
        var draft = new ProductDto(Guid.Empty, 2026, "Product", "",
            decimal.Parse(price, CultureInfo.InvariantCulture), decimal.Parse(vat, CultureInfo.InvariantCulture),
            deposit is null ? null : decimal.Parse(deposit, CultureInfo.InvariantCulture),
            new LocalDate(2026, 8, 1), true);

        var result = await _catalog.As(Caller, Guid.NewGuid()).CreateProductAsync(draft);

        result.Succeeded.Should().BeTrue();
        await _repo.Received(1).AddProductAsync(Arg.Is<Product>(p =>
            p.UnitPriceEur == draft.UnitPriceEur && p.VatRatePercent == draft.VatRatePercent
            && p.DepositAmountEur == draft.DepositAmountEur), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateProductAsync_Fields_UpdatedWithAudit()
    {
        var existing = MakeProduct(name: "Old", price: 10m, vat: 5m);
        existing.CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0);
        existing.UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0);
        _repo.GetProductByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        Product? captured = null;
        await _repo.UpdateProductAsync(Arg.Do<Product>(p => captured = p), Arg.Any<CancellationToken>());

        var actor = Guid.NewGuid();
        _holded.GetChartAsync(Arg.Any<CancellationToken>())
            .Returns([new HoldedChartAccountInfo(75900002, "Hielo", null, Archived: false, 0m)]);
        var draft = new ProductDto(
            existing.Id, 2026, "  New  ", "New desc", 99m, 10m, 25m,
            new LocalDate(2026, 9, 1), IsActive: true, HoldedRevenueAccountNum: 75900002);

        await _catalog.As(Caller, actor).UpdateProductAsync(draft);

        captured.Should().NotBeNull();
        captured!.Id.Should().Be(existing.Id);
        captured.Name.Should().Be("New");
        captured.HoldedRevenueAccountNum.Should().Be(75900002);
        captured.Description.Should().Be("New desc");
        captured.UnitPriceEur.Should().Be(99m);
        captured.VatRatePercent.Should().Be(10m);
        captured.DepositAmountEur.Should().Be(25m);
        captured.OrderableUntil.Should().Be(new LocalDate(2026, 9, 1));
        captured.UpdatedAt.Should().Be(_clock.GetCurrentInstant());
        captured.CreatedAt.Should().Be(Instant.FromUtc(2026, 1, 1, 0, 0));

        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreProductUpdated, StoreAuditSubjectTypes.Product, existing.Id,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdateProductAsync_PriceChanged_LogsFromTo()
    {
        var existing = MakeProduct(name: "Ice", price: 1.23m, vat: 21m, deposit: null);
        _repo.GetProductByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        string? priceDescription = null;
        await _audit.LogAsync(
            StoreAuditActions.StoreProductPriceChanged, StoreAuditSubjectTypes.Product, existing.Id,
            Arg.Do<string>(d => priceDescription = d), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());

        var draft = new ProductDto(
            existing.Id, existing.Year, "Ice", existing.Description,
            UnitPriceEur: 2.34m, VatRatePercent: 21m, DepositAmountEur: null,
            existing.OrderableUntil, IsActive: true);

        await _catalog.As(Caller, Guid.NewGuid()).UpdateProductAsync(draft);

        priceDescription.Should().Be("Price for Ice changed from 1.23 to 2.34");
    }

    [HumansFact]
    public async Task UpdateProductAsync_PriceUnchanged_LogsNoEvent()
    {
        var existing = MakeProduct(name: "Ice", price: 1.23m, vat: 21m, deposit: null);
        _repo.GetProductByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        // Name/VAT/deposit change but price stays the same — no price-change event.
        var draft = new ProductDto(
            existing.Id, existing.Year, "Ice Cold", existing.Description,
            UnitPriceEur: 1.23m, VatRatePercent: 30m, DepositAmountEur: 5m,
            existing.OrderableUntil, IsActive: true);

        await _catalog.As(Caller, Guid.NewGuid()).UpdateProductAsync(draft);

        await _audit.DidNotReceive().LogAsync(
            StoreAuditActions.StoreProductPriceChanged, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdateProductAsync_MissingProduct_IsRefused()
    {
        _repo.GetProductByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((Product?)null);

        var draft = new ProductDto(
            Guid.NewGuid(), 2026, "Tent", "", 10m, 21m, null,
            new LocalDate(2026, 8, 1), IsActive: true);

        var result = await _catalog.As(Caller, Guid.NewGuid()).UpdateProductAsync(draft);
        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("Product * not found*");
        await _repo.DidNotReceive().UpdateProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateProductAsync_ExistingLines_KeepSnapshotPrice()
    {
        // Snapshot semantics: a line added before a price change keeps the original price.
        var product = MakeProduct(name: "Tent", price: 50m, vat: 21m, deposit: 100m);
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);

        var orderId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, Year = 2026, State = OrderState.Open });

        OrderLine? capturedLine = null;
        await _repo.AddLineAsync(Arg.Do<OrderLine>(l => capturedLine = l), Arg.Any<CancellationToken>());

        await _service.As(Caller, Guid.NewGuid()).AddLineAsync(orderId, product.Id, 2);

        capturedLine.Should().NotBeNull();
        capturedLine!.UnitPriceSnapshot.Should().Be(50m);
        capturedLine.VatRateSnapshot.Should().Be(21m);
        capturedLine.DepositAmountSnapshot.Should().Be(100m);

        var draft = new ProductDto(
            product.Id, product.Year, product.Name, product.Description,
            UnitPriceEur: 999m, VatRatePercent: 30m, DepositAmountEur: 500m,
            product.OrderableUntil, IsActive: true);

        await _catalog.As(Caller, Guid.NewGuid()).UpdateProductAsync(draft);

        // Line snapshot is set at write-time; updating the product after the fact
        // does NOT mutate the line's snapshot fields.
        capturedLine.UnitPriceSnapshot.Should().Be(50m);
        capturedLine.VatRateSnapshot.Should().Be(21m);
        capturedLine.DepositAmountSnapshot.Should().Be(100m);
    }

    [HumansFact]
    public async Task SaveProductWithResultAsync_FormRequest_CreatesProduct()
    {
        var actor = Guid.NewGuid();
        Product? captured = null;
        await _repo.AddProductAsync(Arg.Do<Product>(p => captured = p), Arg.Any<CancellationToken>());

        var result = await _catalog.As(Caller, actor).SaveProductWithResultAsync(
            new ProductSaveRequest(
                Id: null,
                EventSettingsId: _burn.Id,
                Name: "Tent",
                Description: "Big tent",
                UnitPriceEur: 50m,
                VatRatePercent: 21m,
                DepositAmountEur: 100m,
                OrderableUntil: "2026-08-01",
                IsActive: true,
                HoldedRevenueAccountNum: null));

        result.Succeeded.Should().BeTrue();
        result.Created.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.OrderableUntil.Should().Be(new LocalDate(2026, 8, 1));
    }

    [HumansFact]
    public async Task SaveProductWithResultAsync_InvalidDate_ReturnsFieldError()
    {
        var result = await _catalog.As(Caller, Guid.NewGuid()).SaveProductWithResultAsync(
            new ProductSaveRequest(
                Id: null,
                EventSettingsId: _burn.Id,
                Name: "Tent",
                Description: null,
                UnitPriceEur: 50m,
                VatRatePercent: 21m,
                DepositAmountEur: null,
                OrderableUntil: "not-a-date",
                IsActive: true,
                HoldedRevenueAccountNum: null));

        result.Succeeded.Should().BeFalse();
        result.ErrorField.Should().Be(nameof(ProductSaveRequest.OrderableUntil));
        result.ErrorMessage.Should().Contain("Invalid date");
        await _repo.DidNotReceive().AddProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeactivateProductAsync_Product_InactiveWithAudit()
    {
        var existing = MakeProduct(name: "Tent");
        existing.IsActive = true;
        _repo.GetProductByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        Product? captured = null;
        await _repo.UpdateProductAsync(Arg.Do<Product>(p => captured = p), Arg.Any<CancellationToken>());

        var actor = Guid.NewGuid();
        await _catalog.As(Caller, actor).DeactivateProductAsync(existing.Id);

        captured.Should().NotBeNull();
        captured!.IsActive.Should().BeFalse();
        captured.UpdatedAt.Should().Be(_clock.GetCurrentInstant());

        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreProductDeactivated, StoreAuditSubjectTypes.Product, existing.Id,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task DeactivateProductAsync_MissingProduct_IsRefused()
    {
        _repo.GetProductByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((Product?)null);

        var result = await _catalog.As(Caller, Guid.NewGuid()).DeactivateProductAsync(Guid.NewGuid());
        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("Product * not found*");
        await _repo.DidNotReceive().UpdateProductAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("lookup")]
    [InlineData("save")]
    [InlineData("audit")]
    public async Task DeactivateProduct_PropagatesDependencyFaultsWithoutRefusalFeedback(string stage)
    {
        var product = MakeProduct();
        var failure = new InvalidOperationException("Private catalog persistence diagnostic");
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);
        if (string.Equals(stage, "lookup", StringComparison.Ordinal))
            _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<Product?>(failure));
        if (string.Equals(stage, "save", StringComparison.Ordinal))
            _repo.UpdateProductAsync(product, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        if (string.Equals(stage, "audit", StringComparison.Ordinal))
            _audit.LogAsync(StoreAuditActions.StoreProductDeactivated, StoreAuditSubjectTypes.Product, product.Id,
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>())
                .Returns(Task.FromException(failure));
        var actor = Guid.NewGuid();
        Caller.AsUser(actor);
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(new UserInfo(
            actor, "Tester", false, "en", _clock.GetCurrentInstant(), null, null, null, null,
            null, null, null, null, null, [], [], null));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
        };
        var controller = new StoreAdminController(_service, _catalog, new StoreEvents(_shifts, _clock), users)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.Deactivate(product.Id, eventSettingsId: null));

        thrown.Should().BeSameAs(failure);
        controller.TempData.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("400.50")]
    public async Task SaveSettings_OmittedThreshold_RefusesWithoutWriting(string? threshold)
    {
        var actor = Guid.NewGuid();
        Caller.AsUser(actor);
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        using var services = new ServiceCollection().AddLogging().AddControllers().Services.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
        };
        var controller = new StoreAdminController(_service, _catalog, new StoreEvents(_shifts, _clock), users)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };
        var fields = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase)
        {
            ["StripeGatewayTreasuryId"] = "gateway"
        };
        if (threshold is not null) fields["SimplifiedInvoiceThresholdEur"] = threshold;
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(StoreSettingsViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext { Metadata = metadata });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (StoreSettingsViewModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, binding.ValidationState, "", model);

        (await controller.SaveSettings(model)).Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#store");

        if (threshold is null)
        {
            controller.ModelState[nameof(StoreSettingsViewModel.SimplifiedInvoiceThresholdEur)]!.Errors.Should().ContainSingle();
            await _repo.DidNotReceiveWithAnyArgs().SaveSettingsAsync(default!);
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            controller.ModelState.IsValid.Should().BeTrue();
            var expected = decimal.Parse(threshold, CultureInfo.InvariantCulture);
            await _repo.Received(1).SaveSettingsAsync(
                Arg.Is<StoreSettings>(settings => settings.SimplifiedInvoiceThresholdEur == expected
                    && settings.StripeGatewayTreasuryId == "gateway"));
            await _audit.Received(1).LogAsync(StoreAuditActions.StoreSettingsUpdated, StoreAuditSubjectTypes.Settings, Guid.Empty,
                Arg.Any<string>(), actor);
        }
    }

    [HumansTheory]
    [InlineData("UnitPriceEur")]
    [InlineData("VatRatePercent")]
    [InlineData("IsActive")]
    [InlineData("zero")]
    [InlineData("valid")]
    public async Task CatalogSave_MissingPriceOrActive_IsRejected(string scenario)
    {
        var product = MakeProduct(price: 10m, vat: 21m);
        product.IsActive = false;
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);
        var actor = Guid.NewGuid();
        Caller.AsUser(actor);
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
        };
        var controller = new StoreAdminController(_service, _catalog, new StoreEvents(_shifts, _clock), users)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };
        var zero = string.Equals(scenario, "zero", StringComparison.Ordinal);
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["Id"] = product.Id.ToString(),
            ["EventSettingsId"] = _burn.Id.ToString(),
            ["Name"] = "Updated",
            ["Description"] = "Details",
            ["UnitPriceEur"] = zero ? "0" : "20",
            ["VatRatePercent"] = zero ? "0" : "10",
            ["IsActive"] = zero ? "false" : "true",
            ["OrderableUntil"] = "2026-10-01"
        };
        var missing = !zero && !string.Equals(scenario, "valid", StringComparison.Ordinal);
        if (missing) fields.Remove(scenario);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(ProductInputModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(ProductInputModel)
        });
        var context = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(context);
        var model = (ProductInputModel)context.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, null, "", model);

        var result = await controller.Save(model);

        if (missing)
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
            controller.ModelState[scenario]!.Errors.Should().ContainSingle();
            product.UnitPriceEur.Should().Be(10m);
            product.VatRatePercent.Should().Be(21m);
            product.IsActive.Should().BeFalse();
            _repo.ReceivedCalls().Should().BeEmpty();
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            product.UnitPriceEur.Should().Be(zero ? 0m : 20m);
            product.VatRatePercent.Should().Be(zero ? 0m : 10m);
            product.IsActive.Should().Be(!zero);
            await _repo.Received(1).UpdateProductAsync(product, Arg.Any<CancellationToken>());
        }
    }

    [HumansFact]
    public async Task GetActiveCatalogAsync_DeactivatedProducts_AreExcluded()
    {
        // GetActiveProductsForYearAsync filters by IsActive at the repo layer.
        // Verify the service relays that contract: a deactivated product is not in the
        // collection returned from the repo.
        _repo.GetActiveProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([]);

        var result = await _catalog.GetActiveCatalogAsync(new StoreEventKey(null, 2026, OwnsUnstampedRows: true));

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateStripeCheckoutSessionAsync_Order_BuildsSession()
    {
        var order = MakeOrderDto(balanceEur: 50m, counterpartyName: "Camp Alpha", email: "camp@example.test");
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(new Order { Id = order.Id });
        _stripeService.CreateCheckoutSessionAsync(
                order.Id,
                42.50m,
                "https://humans.test/Store/Order/1",
                "https://humans.test/Store/Order/1",
                "camp@example.test",
                "Nobodies Collective - Camp Alpha",
                Arg.Any<CancellationToken>(),
                Arg.Any<Guid?>(),
                Arg.Any<string?>())
            .Returns(OpenSession("cs_built", "https://stripe.test/session"));

        var url = await _service.CreateStripeCheckoutSessionAsync(
            order,
            42.50m,
            "https://humans.test/Store/Order/1");

        url.SessionUrl.Should().Be("https://stripe.test/session");
        url.ErrorKey.Should().BeNull();
    }

    [HumansFact]
    public async Task CreateStripeCheckoutSessionAsync_PendingPayment_IsRejected()
    {
        // A captured-but-uncleared mandate does not count as paid, so the balance still
        // looks open — the pending row alone must stop a second payment.
        var order = MakeOrderDto(balanceEur: 50m) with
        {
            Payments =
            [
                new OrderPaymentDto(Guid.NewGuid(), 30m, PaymentMethod.Stripe, PaymentStatus.Pending, "pi_pending", null, Instant.FromUtc(2026, 5, 1, 0, 0), null),
                new OrderPaymentDto(Guid.NewGuid(), -10m, PaymentMethod.Refund, PaymentStatus.Pending, null, "re_pending", default, null),
                new OrderPaymentDto(Guid.NewGuid(), 40m, PaymentMethod.Stripe, PaymentStatus.Paid, "pi_paid", null, default, null),
                new OrderPaymentDto(Guid.NewGuid(), 50m, PaymentMethod.Stripe, PaymentStatus.Failed, "pi_failed", null, default, null)
            ]
        };
        _stripeService.IsStoreCheckoutConfigured.Returns(true);

        order.PendingSettlementTotalEur.Should().Be(30m);
        var page = await _service.GetOrderPageDataAsync(order, canEdit: false, canPayAuthorized: true);
        page.CanPay.Should().BeFalse();
        var refundOnly = order with { Payments = order.Payments.Where(p => p.AmountEur < 0).ToList() };
        refundOnly.PendingSettlementTotalEur.Should().Be(0m);
        var refundPage = await _service.GetOrderPageDataAsync(refundOnly, canEdit: false, canPayAuthorized: true);
        refundPage.CanPay.Should().BeTrue();

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 20m, "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_PaymentPending");
        result.SessionUrl.Should().BeNull();
        await _stripeService.DidNotReceive().CreateCheckoutSessionAsync(
            Arg.Any<Guid>(),
            Arg.Any<decimal>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<string?>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CreateStripeCheckoutSessionAsync_AmountAboveBalance_IsRejected()
    {
        var order = MakeOrderDto(balanceEur: 10m);
        _stripeService.IsStoreCheckoutConfigured.Returns(true);

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 10.01m, "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_PaymentAboveBalance");
        result.MaximumAmount.Should().Be(10m);
        result.SessionUrl.Should().BeNull();
        await _stripeService.DidNotReceive().CreateCheckoutSessionAsync(
            Arg.Any<Guid>(),
            Arg.Any<decimal>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<string?>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CreateStripeCheckoutSessionAsync_StripeUnconfigured_IsRejected()
    {
        var order = MakeOrderDto(balanceEur: 10m);
        _stripeService.IsStoreCheckoutConfigured.Returns(false);

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 5m, "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_CheckoutUnconfigured");
        result.SessionUrl.Should().BeNull();
    }

    [HumansTheory]
    [InlineData("0.001")]
    [InlineData("1.005")]
    [InlineData("9.999")]
    public async Task CheckoutMoney_FractionalCents_AreRejected(string text)
    {
        _stripeService.IsStoreCheckoutConfigured.Returns(true);

        var result = await _service.CreateStripeCheckoutSessionAsync(MakeOrderDto(balanceEur: 10m),
            decimal.Parse(text, CultureInfo.InvariantCulture), "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_PaymentPrecision");
        result.SessionUrl.Should().BeNull();
        await _stripeService.DidNotReceiveWithAnyArgs().CreateCheckoutSessionAsync(default, default,
            default!, default!, default, default!);
    }

    [HumansTheory]
    [InlineData("1000000")]
    [InlineData("9999999999.99")]
    [InlineData("79228162514264337593543950335")]
    public async Task CheckoutMoney_AboveStripeLimit_IsRejected(string text)
    {
        var amount = decimal.Parse(text, CultureInfo.InvariantCulture);
        var order = MakeOrderDto(balanceEur: amount);
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(new Order { Id = order.Id });
        _stripeService.CreateCheckoutSessionAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(OpenSession("cs_oversized", "https://stripe.test/oversized"));

        var result = await _service.CreateStripeCheckoutSessionAsync(order, amount,
            "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_PaymentAboveCheckoutLimit");
        result.MaximumAmount.Should().Be(999_999.99m);
        result.SessionUrl.Should().BeNull();
        await _stripeService.DidNotReceiveWithAnyArgs().CreateCheckoutSessionAsync(default, default,
            default!, default!, default, default!);
        await _repo.DidNotReceiveWithAnyArgs().GetOrderByIdAsync(default);
    }

    [HumansTheory]
    [InlineData("0.50")]
    [InlineData("1.2300")]
    [InlineData("10.00")]
    [InlineData("999999.99")]
    public async Task CheckoutMoney_ExactCents_PassedToStripe(string text)
    {
        var amount = decimal.Parse(text, CultureInfo.InvariantCulture);
        var order = MakeOrderDto(balanceEur: Math.Max(10m, amount));
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(new Order { Id = order.Id });
        _stripeService.CreateCheckoutSessionAsync(order.Id, amount, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(OpenSession("cs_cents", "https://stripe.test/session"));

        var result = await _service.CreateStripeCheckoutSessionAsync(order, amount,
            "https://humans.test/order");

        result.ErrorKey.Should().BeNull();
        result.SessionUrl.Should().Be("https://stripe.test/session");
        await _stripeService.Received(1).CreateCheckoutSessionAsync(order.Id, amount,
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Checkout_UnchangedAmount_ReplaysOpenAttempt()
    {
        var order = MakeOrderDto(balanceEur: 50m);
        var attemptId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(new Order
        {
            Id = order.Id,
            CheckoutAttemptId = attemptId,
            CheckoutSessionId = "cs_open",
            CheckoutAmountEur = 20m,
        });
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _stripeService.CreateCheckoutSessionAsync(order.Id, 20m, Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), attemptId, Arg.Is<string?>(s => s == null))
            .Returns(OpenSession("cs_open", "https://stripe.test/open"));

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 20m,
            "https://humans.test/order");

        result.SessionUrl.Should().Be("https://stripe.test/open");
        await _stripeService.Received(1).CreateCheckoutSessionAsync(Arg.Any<Guid>(), Arg.Any<decimal>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
        await _repo.DidNotReceiveWithAnyArgs().UpdateOrderAsync(default!);
    }

    [HumansFact]
    public async Task Checkout_ChangedAmount_OpensNewAttempt()
    {
        var order = MakeOrderDto(balanceEur: 50m);
        var oldAttempt = Guid.NewGuid();
        // The second read is the row as a concurrent edit left it during the Stripe round trip.
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(
            new Order { Id = order.Id, CheckoutAttemptId = oldAttempt, CheckoutSessionId = "cs_old", CheckoutAmountEur = 20m },
            new Order
            {
                Id = order.Id,
                CounterpartyName = "Edited meanwhile",
                CheckoutAttemptId = oldAttempt,
                CheckoutSessionId = "cs_old",
                CheckoutAmountEur = 20m,
            });
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _stripeService.CreateCheckoutSessionAsync(order.Id, 30m, Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
                Arg.Is<Guid?>(id => id != null && id != oldAttempt), "cs_old")
            .Returns(OpenSession("cs_new", "https://stripe.test/new"));

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 30m,
            "https://humans.test/order");

        result.SessionUrl.Should().Be("https://stripe.test/new");
        await _repo.Received(1).UpdateOrderAsync(Arg.Is<Order>(o =>
            o.CounterpartyName == "Edited meanwhile"
            && o.CheckoutSessionId == "cs_new" && o.CheckoutAmountEur == 30m
            && o.CheckoutAttemptId != null && o.CheckoutAttemptId != oldAttempt), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Checkout_CompletedAttemptReplay_OpensNoSession()
    {
        var order = MakeOrderDto(balanceEur: 50m);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(new Order
        {
            Id = order.Id,
            CheckoutAttemptId = Guid.NewGuid(),
            CheckoutSessionId = "cs_done",
            CheckoutAmountEur = 20m,
        });
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _stripeService.CreateCheckoutSessionAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<string>(),
                Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
                Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(new StoreCheckoutSessionData("cs_done", order.Id, null, 20m, Status: "complete"));

        var result = await _service.CreateStripeCheckoutSessionAsync(order, 20m,
            "https://humans.test/order");

        result.ErrorKey.Should().Be("Store_PaymentPending");
        await _stripeService.Received(1).CreateCheckoutSessionAsync(Arg.Any<Guid>(), Arg.Any<decimal>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
        await _repo.DidNotReceiveWithAnyArgs().UpdateOrderAsync(default!);
    }

    [HumansFact]
    public async Task Checkout_OpenAttempt_BlocksDeletionUntilExpiry()
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            CheckoutAttemptId = Guid.NewGuid(),
            CheckoutSessionId = "cs_pending",
            CheckoutAmountEur = 20m
        };
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([]);

        var before = (await _service.GetOrderAsync(order.Id))!;
        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(order.Id);

        refusal.Succeeded.Should().BeFalse();
        before.IsDeletable.Should().BeFalse();
        await _repo.DidNotReceive().DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_expired", StoreCheckoutEventKind.CheckoutSessionExpired,
            new StoreCheckoutSessionData("cs_pending", order.Id, null, 20m, Status: "expired")));

        (await _service.GetOrderAsync(order.Id))!.IsDeletable.Should().BeTrue();
        (await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(order.Id)).Succeeded.Should().BeTrue();
        await _repo.Received(1).DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteOrder_CheckoutBeingCreated_WaitsForIt()
    {
        var product = MakeProduct(price: 20m, vat: 0m);
        var order = new Order { Id = Guid.NewGuid(), CampSeasonId = Guid.NewGuid(), Year = 2026 };
        order.Lines.Add(new OrderLine
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ProductId = product.Id,
            Qty = 1,
            UnitPriceSnapshot = 20m,
            VatRateSnapshot = 0m
        });
        var deleted = false;
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(_ => deleted ? null : order);
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(_ => deleted ? null : order);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([product]);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([product]);
        _repo.DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            deleted = true;
            return Task.CompletedTask;
        });
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _stripeService.CreateCheckoutSessionAsync(order.Id, 20m, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(async _ =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                return OpenSession("cs_new", "https://stripe.test/session");
            });
        var quote = (await _service.GetOrderAsync(order.Id))!;
        quote.BalanceEur.Should().Be(20m);
        var opening = _service.CreateStripeCheckoutSessionAsync(quote, 20m, "https://humans.test/order");
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        order.Lines.Clear();
        var deleting = _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(order.Id);
        try
        {
            deleting.IsCompleted.Should().BeFalse();
        }
        finally
        {
            release.TrySetResult();
            await opening;
        }

        (await deleting).Succeeded.Should().BeFalse();
        deleted.Should().BeFalse();
        order.CheckoutSessionId.Should().Be("cs_new");
        await _repo.DidNotReceive().DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CompletedCheckout_Webhook_ClearsOpenAttempt()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(new Order
        {
            Id = orderId,
            CheckoutAttemptId = Guid.NewGuid(),
            CheckoutSessionId = "cs_paid",
            CheckoutAmountEur = 20m,
        });

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_paid",
            StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_paid", orderId, "pi_paid", 20m, PaymentStatus: "paid")));

        await _repo.Received(1).UpdateOrderAsync(Arg.Is<Order>(o =>
            o.Id == orderId && o.CheckoutAttemptId == null && o.CheckoutSessionId == null && o.CheckoutAmountEur == null),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Reconcile_PaidSessionWithoutWebhook_UnblocksNextCheckout()
    {
        var order = MakeOrderDto(balanceEur: 50m);
        var paidAttempt = Guid.NewGuid();
        var row = new Order
        {
            Id = order.Id,
            CheckoutAttemptId = paidAttempt,
            CheckoutSessionId = "cs_paid",
            CheckoutAmountEur = 20m,
        };
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(row);
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>());
        _stripeService.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            new("cs_paid", order.Id, "pi_paid", 20m, PaymentStatus: "paid", Status: "complete"),
        });
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        _stripeService.CreateCheckoutSessionAsync(order.Id, 20m, Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
                Arg.Is<Guid?>(id => id != null && id != paidAttempt), Arg.Is<string?>(s => s == null))
            .Returns(OpenSession("cs_next", "https://stripe.test/next"));

        await _service.As(Caller, Guid.NewGuid()).RecordMissingStripePaymentsAsync();
        var result = await _service.CreateStripeCheckoutSessionAsync(order, 20m,
            "https://humans.test/order");

        result.SessionUrl.Should().Be("https://stripe.test/next");
        row.CheckoutSessionId.Should().Be("cs_next");
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Checkout_NonPositiveAmount_IsRefused(int amount)
    {
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        var result = await _service.CreateStripeCheckoutSessionAsync(MakeOrderDto(balanceEur: 10m), amount,
            "https://humans.test/order");
        result.ErrorKey.Should().Be("Store_PaymentPositive");
        result.SessionUrl.Should().BeNull();
        await _stripeService.DidNotReceiveWithAnyArgs().CreateCheckoutSessionAsync(default, default,
            default!, default!, default, default!);
    }

    [HumansFact]
    public async Task Pay_Refusal_IsLocalizedWithoutStripeDetails()
    {
        using var scope = new CultureScope(CultureCatalog.DefaultCultureCode);
        using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        var localizer = services.GetRequiredService<IStringLocalizer<StoreResource>>();
        var actor = Guid.NewGuid();
        var order = new Order { Id = Guid.NewGuid(), Year = 2026, State = OrderState.Open, CounterpartyName = "Camp" };
        order.Lines.Add(new OrderLine
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ProductId = Guid.NewGuid(),
            Qty = 1,
            UnitPriceSnapshot = 10m
        });
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetOrderByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        _stripeService.IsStoreCheckoutConfigured.Returns(true);
        var failure = new InvalidOperationException("Private Stripe diagnostic");
        _stripeService.CreateCheckoutSessionAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>(),
            Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(Task.FromException<StoreCheckoutSessionData>(failure));
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actor }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var logger = Substitute.For<ILogger<StoreController>>();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
        };
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns("https://humans.test/order");
        var controller = new StoreController(_service, _catalog, new InvoiceService(_repo, _audit, _clock, _holded, _holdedWrite, _stripeService,
            Substitute.For<Humans.Finance.Contracts.IFinanceService>(), _service, TestStoreCaller.Create(Caller), NullLogger<InvoiceService>.Instance), _campService, authorization, users, logger, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = url
        };

        (await controller.Pay(order.Id, "10.01"))
            .Should().BeOfType<RedirectToActionResult>();
        controller.TempData["ErrorMessage"].Should().Be(localizer["Store_PaymentAboveBalance", 10m].Value);
        await _stripeService.DidNotReceiveWithAnyArgs().CreateCheckoutSessionAsync(default, default,
            default!, default!, default, default!);

        (await controller.Pay(order.Id, "5"))
            .Should().BeOfType<RedirectToActionResult>();
        controller.TempData["ErrorMessage"].Should().Be(localizer["Store_CheckoutFailed"].Value);
        controller.TempData["ErrorMessage"]!.ToString().Should().NotContain("Private Stripe diagnostic");
        logger.ReceivedCalls().Should().ContainSingle(call => call.GetMethodInfo().Name == "Log"
            && (LogLevel)call.GetArguments()[0]! == LogLevel.Error && ReferenceEquals(call.GetArguments()[3], failure));
        await _stripeService.Received(1).CreateCheckoutSessionAsync(order.Id, 5m,
            "https://humans.test/order", "https://humans.test/order", Arg.Any<string?>(), Arg.Any<string>(),
            Arg.Is<CancellationToken>(token => !token.CanBeCanceled), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData("record", false)]
    [InlineData("record", true)]
    [InlineData("payment-delete", false)]
    [InlineData("payment-delete", true)]
    [InlineData("order-delete", false)]
    [InlineData("order-delete", true)]
    public async Task AdminLedgerMutations_RepositoryFault_Propagates(string operation, bool lookup)
    {
        var order = new Order { Id = Guid.NewGuid(), State = OrderState.Open, Year = 2026 };
        var paymentId = Guid.NewGuid();
        if (string.Equals(operation, "payment-delete", StringComparison.Ordinal))
            order.Payments.Add(new Payment { Id = paymentId, OrderId = order.Id });
        var failure = new InvalidOperationException("Private persistence diagnostic");
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(_ => lookup
            ? Task.FromException<Order?>(failure) : Task.FromResult<Order?>(order));
        _repo.AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _repo.DeletePaymentAsync(paymentId, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _repo.DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        Func<Task> action = async () =>
        {
            _ = operation switch
            {
                "record" => await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, PaymentMethod.Refund, 10m, "refund-ref", null,
                    null),
                "payment-delete" => await _service.As(Caller, Guid.NewGuid()).DeletePaymentAsync(order.Id, paymentId),
                _ => await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(order.Id)
            };
        };
        (await Assert.ThrowsAsync<InvalidOperationException>(action)).Should().BeSameAs(failure);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansTheory]
    [InlineData(nameof(PaymentMethod.DepositReturn), false, false)]
    [InlineData(nameof(PaymentMethod.DepositReturn), false, true)]
    [InlineData(nameof(PaymentMethod.DepositReturn), true, false)]
    [InlineData(nameof(PaymentMethod.DepositReturn), true, true)]
    [InlineData(nameof(PaymentMethod.Refund), false, false)]
    [InlineData(nameof(PaymentMethod.Refund), false, true)]
    [InlineData(nameof(PaymentMethod.Refund), true, false)]
    [InlineData(nameof(PaymentMethod.Refund), true, true)]
    public async Task RecordAdminPaymentAsync_OverlongMetadata_IsRejected(
        string methodName, bool notesField, bool oversized)
    {
        var method = Enum.Parse<PaymentMethod>(methodName);
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(MakeDepositOrder(orderId, depositTotal: 50m));
        var maximum = notesField ? 1000 : 200;
        var value = new string('x', maximum + (oversized ? 1 : 0));
        var reference = notesField ? "re_123" : $" {value} ";
        var notes = notesField ? $" {value} " : null;

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, method, 1m, reference, notes,
            null, productId: DepositProductId);

        if (oversized)
        {
            result.Succeeded.Should().BeFalse();
            result.Refusal.Should().Contain(maximum.ToString(CultureInfo.InvariantCulture));
            await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Succeeded.Should().BeTrue(result.Refusal);
            await _repo.Received(1).AddPaymentAsync(Arg.Is<Payment>(p =>
                p.ExternalRef == (notesField ? "re_123" : value) && p.Notes == (notesField ? value : null)),
                Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(nameof(PaymentMethod.DepositReturn), "150.00", "150.00")]
    [InlineData(nameof(PaymentMethod.Refund), "80.00", "-80.00")]
    public async Task RecordAdminPaymentAsync_Refund_StoredNegative(
        string methodName, decimal entered, decimal stored)
    {
        var method = Enum.Parse<PaymentMethod>(methodName);
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(MakeDepositOrder(orderId, depositTotal: 150m));

        await _service.As(Caller, actor).RecordAdminPaymentAsync(orderId, method, entered, " re_123 ", "2 of 3 fences back", null, productId: DepositProductId);

        await _repo.Received(1).AddPaymentAsync(
            Arg.Is<Payment>(p =>
                p.OrderId == orderId &&
                p.AmountEur == stored &&
                p.Method == method &&
                p.MethodName == method &&
                p.Status == PaymentStatus.Paid &&
                p.ExternalRef == "re_123" &&
                p.Notes == "2 of 3 fences back" &&
                p.RecordedByUserId == actor),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentRecorded, Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            actor, orderId, Arg.Any<string>());
    }

    [HumansTheory]
    [InlineData(nameof(PaymentMethod.DepositReturn), "0.001")]
    [InlineData(nameof(PaymentMethod.Refund), "0.001")]
    [InlineData(nameof(PaymentMethod.DepositReturn), "10000000000")]
    [InlineData(nameof(PaymentMethod.Refund), "10000000000")]
    public async Task ManualPaymentMoney_InexactValues_AreRejected(string methodName, string text)
    {
        var method = Enum.Parse<PaymentMethod>(methodName);
        var order = MakeDepositOrder(Guid.NewGuid(), 9_999_999_999.99m);
        order.Lines.Single().Qty = 2;
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, method,
            decimal.Parse(text, CultureInfo.InvariantCulture), "re_test", null, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain("decimal places");
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(nameof(PaymentMethod.DepositReturn), "0.01")]
    [InlineData(nameof(PaymentMethod.Refund), "0.01")]
    [InlineData(nameof(PaymentMethod.DepositReturn), "0.0100")]
    [InlineData(nameof(PaymentMethod.Refund), "0.0100")]
    [InlineData(nameof(PaymentMethod.DepositReturn), "9999999999.99")]
    [InlineData(nameof(PaymentMethod.Refund), "9999999999.99")]
    public async Task ManualPaymentMoney_ExactAmounts_KeepSign(string methodName, string text)
    {
        var method = Enum.Parse<PaymentMethod>(methodName);
        var amount = decimal.Parse(text, CultureInfo.InvariantCulture);
        var order = MakeDepositOrder(Guid.NewGuid(), 9_999_999_999.99m);
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, method,
            amount, "re_test", null, null, productId: DepositProductId);

        result.Succeeded.Should().BeTrue();
        var expected = method == PaymentMethod.Refund ? -amount : amount;
        await _repo.Received(1).AddPaymentAsync(Arg.Is<Payment>(p => p.AmountEur == expected), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(null, "2026-02-24", "reference")]
    [InlineData("6a3b8e7cbd5b6f5ec40cbb87", null, "value date")]
    public async Task RecordAdminPaymentAsync_IncompleteBankTransfer_IsRefused(
        string? reference, string? valueDate, string refusal)
    {
        var order = MakeDepositOrder(Guid.NewGuid(), depositTotal: 0m);
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, PaymentMethod.BankTransfer, 10m, reference, null,
            valueDate is null ? null : LocalDatePattern.Iso.Parse(valueDate).Value);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain(refusal);
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(" ", "reason")]
    [InlineData("Camp folded", "before invoicing")]
    public async Task RecordAdminPaymentAsync_WriteOff_IsRefused(string notes, string refusal)
    {
        var order = MakeDepositOrder(Guid.NewGuid(), depositTotal: 0m);
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, PaymentMethod.WriteOff, 10m, null, notes,
            null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain(refusal);
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(nameof(PaymentMethod.Stripe))]
    [InlineData(nameof(PaymentMethod.Manual))]
    public async Task RecordAdminPaymentAsync_OtherMethods_AreRejected(string methodName)
    {
        var method = Enum.Parse<PaymentMethod>(methodName);
        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(Guid.NewGuid(), method, 10m, null, null, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().NotBeNullOrEmpty();
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RecordAdminPaymentAsync_NonPositiveAmount_IsRejected(decimal amount)
    {
        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(Guid.NewGuid(), PaymentMethod.Refund, amount, null, null, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().NotBeNullOrEmpty();
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task RecordAdminPaymentAsync_RefundWithoutReference_IsRejected(string? externalRef)
    {
        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(Guid.NewGuid(), PaymentMethod.Refund, 10m, externalRef, null, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("A refund needs a reference*");
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RecordAdminPaymentAsync_DepositReturnWithoutReference_IsAllowed()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(MakeDepositOrder(orderId, depositTotal: 50m));

        await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, PaymentMethod.DepositReturn, 50m, "  ", null, null, productId: DepositProductId);

        await _repo.Received(1).AddPaymentAsync(
            Arg.Is<Payment>(p => p.Method == PaymentMethod.DepositReturn && p.ExternalRef == null),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RepairPaymentMethodNamesAsync_Rows_CopiedWithAudit()
    {
        var actor = Guid.NewGuid();
        var stripe = new Payment { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), Method = PaymentMethod.Stripe };
        var refund = new Payment { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), Method = PaymentMethod.Refund };
        _repo.GetPaymentsMissingMethodNameAsync(Arg.Any<CancellationToken>()).Returns([stripe, refund]);

        var repaired = await _service.As(Caller, actor).RepairPaymentMethodNamesAsync();

        repaired.Should().Be(2);
        await _repo.Received(1).SetPaymentMethodNameAsync(stripe.Id, PaymentMethod.Stripe, Arg.Any<CancellationToken>());
        await _repo.Received(1).SetPaymentMethodNameAsync(refund.Id, PaymentMethod.Refund, Arg.Any<CancellationToken>());
        await _audit.Received(2).LogAsync(
            StoreAuditActions.StorePaymentMethodBackfilled, Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            actor, Arg.Any<Guid?>(), Arg.Any<string>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalOrder_Mutations_UseItsYearPrices(bool depositReturn)
    {
        var product = MakeProduct(year: 2025, price: 10m, vat: 0m, deposit: 20m);
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CampSeasonId = Guid.NewGuid(),
            Year = 2025,
            State = OrderState.Open,
            Lines = { new OrderLine
            {
                Id = Guid.NewGuid(), ProductId = product.Id, Qty = 1,
                UnitPriceSnapshot = 0m, VatRateSnapshot = 0m,
                DepositAmountSnapshot = depositReturn ? 100m : 0m,
            } },
        };
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2025), Arg.Any<CancellationToken>()).Returns([product]);

        var result = depositReturn
            ? await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(order.Id, PaymentMethod.DepositReturn, 50m, null, null,
                null)
            : await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(order.Id);

        result.Succeeded.Should().BeFalse();
        await _repo.DidNotReceive().DeleteOrderAsync(order.Id, Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RecordAdminPaymentAsync_TeamOrder_IsRejected()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, TeamId = Guid.NewGuid() });

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, PaymentMethod.DepositReturn, 10m, null, null, null);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("Team orders are non-billable.");
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RecordAdminPaymentAsync_ReturnAboveHeldDeposit_IsRejected()
    {
        // €100 deposited, €30 already returned → at most €70 can still come back.
        var orderId = Guid.NewGuid();
        var order = MakeDepositOrder(orderId, depositTotal: 100m);
        order.Payments.Add(new Payment { Id = Guid.NewGuid(), OrderId = orderId, AmountEur = 30m, Method = PaymentMethod.DepositReturn, MethodName = PaymentMethod.DepositReturn, Status = PaymentStatus.Paid, ProductId = DepositProductId });
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var result = await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, PaymentMethod.DepositReturn, 70.01m, null, null, null, productId: DepositProductId);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("Deposit return of EUR 70.01 exceeds the EUR 70.00 of this product's deposit still held*");
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());

        await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, PaymentMethod.DepositReturn, 70m, null, null, null, productId: DepositProductId);

        await _repo.Received(1).AddPaymentAsync(Arg.Is<Payment>(p => p.AmountEur == 70m), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RecordAdminPaymentAsync_Refund_HasNoCap()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(MakeDepositOrder(orderId, depositTotal: 100m));

        await _service.As(Caller, Guid.NewGuid()).RecordAdminPaymentAsync(orderId, PaymentMethod.Refund, 5000m, "re_123", null, null);

        await _repo.Received(1).AddPaymentAsync(Arg.Is<Payment>(p => p.AmountEur == -5000m), Arg.Any<CancellationToken>());
    }

    private static readonly Guid DepositProductId = Guid.NewGuid();

    /// <summary>An issued camp order with one line carrying exactly <paramref name="depositTotal"/> in deposit.</summary>
    private static Order MakeDepositOrder(Guid orderId, decimal depositTotal) => new()
    {
        Id = orderId,
        CampSeasonId = Guid.NewGuid(),
        State = OrderState.InvoiceIssued,
        Lines = { new OrderLine { Id = Guid.NewGuid(), OrderId = orderId, ProductId = DepositProductId, Qty = 1, UnitPriceSnapshot = 10m, VatRateSnapshot = 21m, DepositAmountSnapshot = depositTotal } },
    };

    [HumansFact]
    public async Task CompletedCheckout_KnownPaymentIntent_IsNoop()
    {
        var orderId = Guid.NewGuid();
        var paymentIntentId = "pi_test_dup";
        _repo.StripePaymentIntentExistsAsync(paymentIntentId, Arg.Any<CancellationToken>())
            .Returns(true);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_duplicate", StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_duplicate", orderId, paymentIntentId, 42.50m, PaymentStatus: "paid")));

        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CompletedCheckout_NonPositiveAmount_IsSkipped()
    {
        var orderId = Guid.NewGuid();
        _repo.StripePaymentIntentExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_zero", StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_zero", orderId, "pi_x", 0m, PaymentStatus: "paid")));

        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task HandleStripeCheckoutWebhookEventAsync_PaidSession_RecordsPaid()
    {
        var orderId = Guid.NewGuid();
        _repo.StripePaymentIntentExistsAsync("pi_checkout", Arg.Any<CancellationToken>())
            .Returns(false);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_checkout",
            StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_checkout", orderId, "pi_checkout", 42.50m, PaymentStatus: "paid")));

        await _repo.Received(1).AddPaymentAsync(
            Arg.Is<Payment>(p =>
                p.OrderId == orderId &&
                p.StripePaymentIntentId == "pi_checkout" &&
                p.AmountEur == 42.50m &&
                p.Status == PaymentStatus.Paid &&
                p.Method == PaymentMethod.Stripe &&
                p.MethodName == PaymentMethod.Stripe &&
                p.RecordedByUserId == null),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentRecorded, StoreAuditSubjectTypes.Payment, Arg.Any<Guid>(),
            Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task HandleStripeCheckoutWebhookEventAsync_UnpaidSession_RecordsPending()
    {
        // SEPA / async Bizum: completed fires with payment_status "unpaid": only the mandate is captured.
        var orderId = Guid.NewGuid();
        _repo.StripePaymentIntentExistsAsync("pi_sepa", Arg.Any<CancellationToken>())
            .Returns(false);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_sepa",
            StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_sepa", orderId, "pi_sepa", 50m, PaymentStatus: "unpaid")));

        await _repo.Received(1).AddPaymentAsync(
            Arg.Is<Payment>(p =>
                p.OrderId == orderId &&
                p.StripePaymentIntentId == "pi_sepa" &&
                p.AmountEur == 50m &&
                p.Status == PaymentStatus.Pending),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompletedCheckout_RetryAfterFailure_RecordsOnce(bool paid, bool cancelled)
    {
        var orderId = Guid.NewGuid();
        var recorded = new List<Payment>();
        _repo.StripePaymentIntentExistsAsync("pi_retry").Returns(_ => recorded.Count > 0);
        Exception failure = cancelled
            ? new OperationCanceledException()
            : new InvalidOperationException("Payment storage unavailable");
        _repo.AddPaymentAsync(Arg.Any<Payment>()).Returns(Task.FromException(failure));
        var evt = new StoreCheckoutWebhookEvent("evt_retry", StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_retry", orderId, "pi_retry", 42.50m, PaymentStatus: paid ? "paid" : "unpaid"));

        Func<Task> process = () => _service.HandleStripeCheckoutWebhookEventAsync(evt);
        (await process.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        recorded.Should().BeEmpty();
        _repo.AddPaymentAsync(Arg.Any<Payment>()).Returns(call =>
        {
            recorded.Add(call.Arg<Payment>());
            return Task.CompletedTask;
        });

        await process();
        await process();

        var payment = recorded.Should().ContainSingle().Subject;
        payment.OrderId.Should().Be(orderId);
        payment.StripePaymentIntentId.Should().Be("pi_retry");
        payment.AmountEur.Should().Be(42.50m);
        payment.Status.Should().Be(paid ? PaymentStatus.Paid : PaymentStatus.Pending);
        await _audit.Received(1).LogAsync(StoreAuditActions.StorePaymentRecorded, StoreAuditSubjectTypes.Payment,
            payment.Id, Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task HandleStripeCheckoutWebhookEventAsync_IncompleteSession_IsSkipped()
    {
        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_checkout",
            StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_checkout", null, "pi_checkout", 42.50m, PaymentStatus: "paid")));

        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AsyncPaymentSucceeded_MatchingPending_BecomesPaid()
    {
        var orderId = Guid.NewGuid();
        var pending = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Pending,
            StripePaymentIntentId = "pi_sepa"
        };
        _repo.GetPaymentByIntentIdAsync("pi_sepa", Arg.Any<CancellationToken>())
            .Returns(pending);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_succeeded",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentSucceeded,
            new StoreCheckoutSessionData("cs_sepa", orderId, "pi_sepa", 50m)));

        await _repo.Received(1).UpdatePaymentStatusAsync(pending.Id, PaymentStatus.Paid, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentSettled, StoreAuditSubjectTypes.Payment, pending.Id,
            Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task AsyncPaymentSucceeded_AlreadyPaid_IsNoop()
    {
        var orderId = Guid.NewGuid();
        var paid = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Paid,
            StripePaymentIntentId = "pi_sepa"
        };
        _repo.GetPaymentByIntentIdAsync("pi_sepa", Arg.Any<CancellationToken>())
            .Returns(paid);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_succeeded_redeliver",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentSucceeded,
            new StoreCheckoutSessionData("cs_sepa", orderId, "pi_sepa", 50m)));

        await _repo.DidNotReceive().UpdatePaymentStatusAsync(Arg.Any<Guid>(), Arg.Any<PaymentStatus>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(StoreCheckoutEventKind.CheckoutSessionAsyncPaymentSucceeded, true)]
    [InlineData(StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed, false)]
    public async Task AsyncPayment_OutOfOrder_KeepsTerminalState(
        StoreCheckoutEventKind kind, bool succeeded)
    {
        var status = succeeded ? PaymentStatus.Paid : PaymentStatus.Failed;
        var orderId = Guid.NewGuid();
        Payment? recorded = null;
        _repo.GetPaymentByIntentIdAsync("pi_ooo", Arg.Any<CancellationToken>())
            .Returns(_ => recorded);
        _repo.StripePaymentIntentExistsAsync("pi_ooo", Arg.Any<CancellationToken>())
            .Returns(_ => recorded is not null);
        await _repo.AddPaymentAsync(Arg.Do<Payment>(p => recorded = p), Arg.Any<CancellationToken>());
        var terminal = new StoreCheckoutWebhookEvent("evt_ooo", kind,
            new StoreCheckoutSessionData("cs_ooo", orderId, "pi_ooo", 75m));

        await _service.HandleStripeCheckoutWebhookEventAsync(terminal);
        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_completed_late", StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_ooo", orderId, "pi_ooo", 75m, PaymentStatus: "unpaid")));
        await _service.HandleStripeCheckoutWebhookEventAsync(terminal);

        recorded.Should().NotBeNull();
        recorded!.Status.Should().Be(status);
        recorded.OrderId.Should().Be(orderId);
        recorded.StripePaymentIntentId.Should().Be("pi_ooo");
        recorded.AmountEur.Should().Be(75m);
        await _repo.Received(1).AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdatePaymentStatusAsync(Arg.Any<Guid>(), Arg.Any<PaymentStatus>(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(StoreAuditActions.StorePaymentRecorded, StoreAuditSubjectTypes.Payment,
            recorded.Id, Arg.Is<string>(message => status != PaymentStatus.Failed || message.Contains("Failed")),
            "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task CompletedCheckout_ConcurrentSettlement_KeepsOnePayment(bool terminalReadsFirst, bool succeeded)
    {
        var options = TestDbOptions.InMemory<StoreDbContext>();
        await using var db = new StoreDbContext(options);
        var real = new Repository(new TestDbContextFactory<StoreDbContext>(options));
        var intercepted = Substitute.For<IStoreRepository>();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = 0;
        intercepted.GetPaymentByIntentIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var result = await real.GetPaymentByIntentIdAsync(call.ArgAt<string>(0));
                if (terminalReadsFirst && Interlocked.Exchange(ref paused, 1) == 0)
                {
                    read.SetResult();
                    await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                }
                return result;
            });
        intercepted.StripePaymentIntentExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var result = await real.StripePaymentIntentExistsAsync(call.ArgAt<string>(0));
                if (!terminalReadsFirst && Interlocked.Exchange(ref paused, 1) == 0)
                {
                    read.SetResult();
                    await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                }
                return result;
            });
        intercepted.GetOrderByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => real.GetOrderByIdAsync(call.ArgAt<Guid>(0)));
        intercepted.AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>())
            .Returns(call => real.AddPaymentAsync(call.ArgAt<Payment>(0)));
        intercepted.UpdatePaymentStatusAsync(Arg.Any<Guid>(), Arg.Any<PaymentStatus>(), Arg.Any<CancellationToken>())
            .Returns(call => real.UpdatePaymentStatusAsync(call.ArgAt<Guid>(0), call.ArgAt<PaymentStatus>(1)));
        Service NewService() => new(intercepted, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts,
            _stripeService, new CatalogService(intercepted, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<CatalogService>.Instance),
            new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<Service>.Instance);
        var orderId = Guid.NewGuid();
        db.Orders.Add(new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            CreatedAt = _clock.GetCurrentInstant(),
            UpdatedAt = _clock.GetCurrentInstant()
        });
        await db.SaveChangesAsync();
        var session = new StoreCheckoutSessionData("cs_overlap", orderId, "pi_overlap", 75m, PaymentStatus: "unpaid");
        var completed = new StoreCheckoutWebhookEvent("evt_completed", StoreCheckoutEventKind.CheckoutSessionCompleted, session);
        var terminal = new StoreCheckoutWebhookEvent("evt_settled", succeeded
            ? StoreCheckoutEventKind.CheckoutSessionAsyncPaymentSucceeded : StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed, session);
        var first = NewService().HandleStripeCheckoutWebhookEventAsync(terminalReadsFirst ? terminal : completed);
        await read.Task.WaitAsync(TestContext.Current.CancellationToken);
        var second = NewService().HandleStripeCheckoutWebhookEventAsync(terminalReadsFirst ? completed : terminal);
        release.SetResult();
        await Task.WhenAll(first, second);
        var rows = await db.Payments.AsNoTracking().ToListAsync();
        rows.Should().ContainSingle();
        rows[0].Status.Should().Be(succeeded ? PaymentStatus.Paid : PaymentStatus.Failed);
        rows[0].AmountEur.Should().Be(75m);
        await _audit.Received(1).LogAsync(StoreAuditActions.StorePaymentRecorded, StoreAuditSubjectTypes.Payment,
            Arg.Any<Guid>(), Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task AsyncPaymentFailed_MatchingPending_BecomesFailed()
    {
        // SEPA bounces after completed: the order returns to unpaid, NOT paid-then-reversed.
        var orderId = Guid.NewGuid();
        var pending = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Pending,
            StripePaymentIntentId = "pi_bounce"
        };
        _repo.GetPaymentByIntentIdAsync("pi_bounce", Arg.Any<CancellationToken>())
            .Returns(pending);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_failed",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed,
            new StoreCheckoutSessionData("cs_bounce", orderId, "pi_bounce", 50m)));

        await _repo.Received(1).UpdatePaymentStatusAsync(pending.Id, PaymentStatus.Failed, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentFailed, StoreAuditSubjectTypes.Payment, pending.Id,
            Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task AsyncPaymentFailed_AlreadyFailed_IsNoop()
    {
        var orderId = Guid.NewGuid();
        var failed = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Failed,
            StripePaymentIntentId = "pi_bounce"
        };
        _repo.GetPaymentByIntentIdAsync("pi_bounce", Arg.Any<CancellationToken>())
            .Returns(failed);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_failed_redeliver",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed,
            new StoreCheckoutSessionData("cs_bounce", orderId, "pi_bounce", 50m)));

        await _repo.DidNotReceive().UpdatePaymentStatusAsync(Arg.Any<Guid>(), Arg.Any<PaymentStatus>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AsyncPaymentFailed_NoRowNoOrder_IsNoop()
    {
        // Without order metadata the terminal failure cannot be attributed to an order.
        _repo.GetPaymentByIntentIdAsync("pi_nothing", Arg.Any<CancellationToken>())
            .Returns((Payment?)null);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_failed_orphan",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed,
            new StoreCheckoutSessionData("cs_nothing", null, "pi_nothing", 50m)));

        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdatePaymentStatusAsync(Arg.Any<Guid>(), Arg.Any<PaymentStatus>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CompletedThenFailed_Order_StaysUnpaid()
    {
        // End-to-end of the SEPA-bounce path through the public handler: completed(unpaid) records
        // Pending, then async_payment_failed flips it to Failed. The order is never marked paid.
        var orderId = Guid.NewGuid();
        Payment? recorded = null;
        _repo.StripePaymentIntentExistsAsync("pi_seq", Arg.Any<CancellationToken>())
            .Returns(_ => recorded is not null);
        await _repo.AddPaymentAsync(Arg.Do<Payment>(p => recorded = p), Arg.Any<CancellationToken>());
        _repo.GetPaymentByIntentIdAsync("pi_seq", Arg.Any<CancellationToken>())
            .Returns(_ => recorded);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_seq_completed",
            StoreCheckoutEventKind.CheckoutSessionCompleted,
            new StoreCheckoutSessionData("cs_seq", orderId, "pi_seq", 50m, PaymentStatus: "unpaid")));

        recorded.Should().NotBeNull();
        recorded!.Status.Should().Be(PaymentStatus.Pending);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_seq_failed",
            StoreCheckoutEventKind.CheckoutSessionAsyncPaymentFailed,
            new StoreCheckoutSessionData("cs_seq", orderId, "pi_seq", 50m)));

        await _repo.Received(1).UpdatePaymentStatusAsync(recorded.Id, PaymentStatus.Failed, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CheckoutSessionExpired_OrphanPending_IsRemoved()
    {
        var orderId = Guid.NewGuid();
        var pending = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Pending,
            StripePaymentIntentId = "pi_expired"
        };
        _repo.GetPaymentByIntentIdAsync("pi_expired", Arg.Any<CancellationToken>())
            .Returns(pending);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_expired",
            StoreCheckoutEventKind.CheckoutSessionExpired,
            new StoreCheckoutSessionData("cs_expired", orderId, "pi_expired", 50m)));

        await _repo.Received(1).DeletePaymentAsync(pending.Id, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentExpired, StoreAuditSubjectTypes.Payment, pending.Id,
            Arg.Any<string>(), "StripeWebhook", orderId, StoreAuditSubjectTypes.Order);
    }

    [HumansFact]
    public async Task CheckoutSessionExpired_SettledPayment_IsUntouched()
    {
        var paid = new Payment
        {
            Id = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            AmountEur = 50m,
            Method = PaymentMethod.Stripe,
            MethodName = PaymentMethod.Stripe,
            Status = PaymentStatus.Paid,
            StripePaymentIntentId = "pi_expired_paid"
        };
        _repo.GetPaymentByIntentIdAsync("pi_expired_paid", Arg.Any<CancellationToken>())
            .Returns(paid);

        await _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
            "evt_expired_paid",
            StoreCheckoutEventKind.CheckoutSessionExpired,
            new StoreCheckoutSessionData("cs_expired_paid", paid.OrderId, "pi_expired_paid", 50m)));

        await _repo.DidNotReceive().DeletePaymentAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    private static Product MakeProduct(
        string name = "Test product",
        decimal price = 10m,
        decimal vat = 21m,
        decimal? deposit = null,
        LocalDate? orderableUntil = null,
        int year = 2026)
    {
        return new Product
        {
            Id = Guid.NewGuid(),
            Year = year,
            Name = name,
            Description = string.Empty,
            UnitPriceEur = price,
            VatRatePercent = vat,
            DepositAmountEur = deposit,
            OrderableUntil = orderableUntil ?? new LocalDate(2026, 12, 31),
            IsActive = true,
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0)
        };
    }

    private static CampInfo MakeCampInfo(Guid campId, Guid seasonId, string seasonName, Guid leadUserId) =>
        new(
            campId,
            Slug: "camp-alpha",
            ContactEmail: string.Empty,
            ContactPhone: string.Empty,
            IsSwissCamp: false,
            TimesAtNowhere: 0,
            Seasons:
            [
                new CampSeasonInfo(
                    seasonId,
                    campId,
                    2026,
                    null,
                    seasonName,
                    string.Empty,
                    string.Empty,
                    [],
                    CampSeasonStatus.Active,
                    YesNoMaybe.Yes,
                    YesNoMaybe.No,
                    AdultPlayspacePolicy.No,
                    MemberCount: 0,
                    SoundZone: null,
                    SpaceRequirement: null,
                    ElectricalGrid: null,
                    EeSlotCount: 0,
                    EeGrantedCount: null,
                    JoinedMemberCount: null)
                {
                    LeadUserIds = [leadUserId]
                }
            ]);

    private static CampSeasonInfo MakeCampSeasonInfo(Guid seasonId, string name, int year) =>
        new(seasonId, Guid.NewGuid(), year, null, name, string.Empty, string.Empty, [],
            CampSeasonStatus.Active, YesNoMaybe.Yes, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null);

    private static StoreCheckoutSessionData OpenSession(string sessionId, string url) =>
        new(sessionId, null, null, null, Status: "open", Url: url);

    private static OrderDto MakeOrderDto(
        decimal balanceEur,
        string? counterpartyName = null,
        string? email = null)
    {
        return new OrderDto(
            Id: Guid.NewGuid(),
            CampSeasonId: Guid.NewGuid(),
            TeamId: null,
            CounterpartyType: OrderCounterpartyType.Camp,
            CounterpartyDisplayName: counterpartyName ?? "Camp",
            Year: 2026,
            State: OrderState.Open,
            CounterpartyName: counterpartyName,
            CounterpartyVatId: null,
            CounterpartyAddress: null,
            CounterpartyCountryCode: null,
            CounterpartyEmail: email,
            IssuedInvoiceId: null,
            Lines: [],
            Payments: [],
            LinesSubtotalEur: balanceEur,
            VatTotalEur: 0m,
            DepositTotalEur: 0m,
            PaymentsTotalEur: 0m,
            BalanceEur: balanceEur,
            CreatedAt: default);
    }

    [HumansFact]
    public async Task CreateOrderAsync_NobodyCaller_IsDenied()
    {
        Caller.AsNobody();

        var act = () => _service.CreateOrderAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RepairOrderYearsAsync_PlainMember_IsDenied()
    {
        var member = Guid.NewGuid();
        _callerRoles.IsUserAdminAsync(member, Arg.Any<CancellationToken>()).Returns(false);

        var act = () => _service.As(Caller, member).RepairOrderYearsAsync();

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task RecordAdminPaymentAsync_StoreAdminBankTransfer_IsDenied()
    {
        var storeAdmin = Guid.NewGuid();
        _callerRoles.IsUserAdminAsync(storeAdmin, Arg.Any<CancellationToken>()).Returns(false);
        _callerRoles.HasActiveRoleAsync(storeAdmin, StoreRoles.StoreAdmin, Arg.Any<CancellationToken>()).Returns(true);
        var order = new Order { Id = Guid.NewGuid(), Year = 2026, State = OrderState.Open, CampSeasonId = Guid.NewGuid() };
        _repo.GetOrderWithLinesAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var act = () => _service.As(Caller, storeAdmin).RecordAdminPaymentAsync(
            order.Id, PaymentMethod.BankTransfer, 10m, "mv-1", null, new LocalDate(2026, 6, 1));

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
    }

    private Task<IndexData> MemberIndexAsync(Guid userId)
    {
        _callerRoles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(false);
        return _service.As(Caller, userId).GetIndexDataAsync();
    }
}
