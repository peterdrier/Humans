using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Camps.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Contracts;
using Humans.Teams.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Humans.Store.Services;
using Humans.Store.Services.Dtos;
using Humans.Stripe.Contracts;
using Humans.Base.Enums;
using Humans.Holded.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Store.Tests.Services;

/// <summary>
/// Focused coverage for the polymorphic team-coordinator order path.
/// See <c>src/Sections/Humans.Store/Docs/Store.md</c> (Architecture — the schema decision for why
/// team orders reuse <c>Order</c> rather than a separate table).
/// </summary>
public class ServiceTeamOrdersTests
{
    private FakeCurrentUserContext Caller { get; } = new();
    private readonly ISystemRoleService _callerRoles = Substitute.For<ISystemRoleService>();

    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly ISettingsService _shifts = Substitute.For<ISettingsService>();
    private readonly IStripeService _stripe = Substitute.For<IStripeService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 3, 14, 12, 0));
    private readonly IHoldedService _holded = Substitute.For<IHoldedService>();
    private readonly Service _service;

    public ServiceTeamOrdersTests()
    {
        var storeBurn = BurnFixtures.Burn(year: 2026, timeZoneId: "Europe/Madrid");
        _shifts.GetActiveEventSettings().Returns(storeBurn);
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([storeBurn]);
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _permissions.GetOwnersAsync(StorePermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([]);
        _campService.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<CampInfo>());
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, _permissions, _clock, _shifts, _stripe,
            new CatalogService(_repo, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<CatalogService>.Instance),
            new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller, _callerRoles), NullLogger<Service>.Instance);
    }

    [HumansFact]
    public async Task CreateTeamOrderAsync_Team_WritesOrderForActiveEvent()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(MakeDepartment(teamId, "Kitchen", userId));
        _repo.GetOrderForTeamAsync(teamId, Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns((Order?)null);

        Order? captured = null;
        await _repo.AddOrderAsync(Arg.Do<Order>(o => captured = o), Arg.Any<CancellationToken>());

        var creation = await _service.As(Caller, userId).CreateTeamOrderAsync(teamId);
        creation.Succeeded.Should().BeTrue();
        creation.ErrorKey.Should().BeNull();
        var id = creation.CreatedId!.Value;

        captured.Should().NotBeNull();
        captured!.Id.Should().Be(id);
        captured.TeamId.Should().Be(teamId);
        captured.CampSeasonId.Should().BeNull();
        captured.Year.Should().Be(2026);
        captured.EventSettingsId.Should().Be(_shifts.GetActiveEventSettings()!.Id);
        captured.State.Should().Be(OrderState.Open);
    }

    [HumansFact]
    public async Task CreateTeamOrderAsync_TeamHasOrder_IsRefused()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(MakeDepartment(teamId, "Kitchen", userId));
        _repo.GetOrderForTeamAsync(teamId, Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns(new Order { Id = Guid.NewGuid(), TeamId = teamId, Year = 2026 });

        var result = await _service.As(Caller, userId).CreateTeamOrderAsync(teamId);
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_TeamOrderExists");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateTeamOrderAsync_Subteam_IsRefused()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(MakeDepartment(teamId, "Sub", userId, parentTeamId: parentId));

        var result = await _service.As(Caller, userId).CreateTeamOrderAsync(teamId);
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_DepartmentOnly");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateTeamOrderAsync_TeamNotFound_IsRefused()
    {
        var teamId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns((TeamInfo?)null);

        var result = await _service.As(Caller, Guid.NewGuid()).CreateTeamOrderAsync(teamId);
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_TeamMissing");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateTeamOrderAsync_NoActiveEvent_IsRefused()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _shifts.GetActiveEventSettings().Returns((EventSettingsInfo?)null);
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(MakeDepartment(teamId, "Kitchen", userId));

        var result = await _service.As(Caller, userId).CreateTeamOrderAsync(teamId);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_CreateOrderFailed");
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateOrderAsync_SeasonWithoutEvent_IsRefused()
    {
        var seasonId = Guid.NewGuid();
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(seasonId, Guid.NewGuid(), 2026, null,
                "Camp X", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
                YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null));
        _repo.GetOrdersForCampSeasonAsync(seasonId, Arg.Any<CancellationToken>()).Returns(new List<Order>());

        var result = await _service.As(Caller, Guid.NewGuid()).CreateOrderAsync(seasonId);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_CreateOrderFailed");
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateCounterpartyAsync_TeamOrder_IsRefused()
    {
        var orderId = Guid.NewGuid();
        var teamOrder = new Order { Id = orderId, TeamId = Guid.NewGuid(), CampSeasonId = null, Year = 2026 };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(teamOrder);

        var rejection = await _service.As(Caller, Guid.NewGuid()).UpdateCounterpartyAsync(
                orderId,
                new OrderCounterpartyInput("N", null, null, null, null));
        rejection.Succeeded.Should().BeFalse();
        rejection.ErrorKey.Should().Be("Store_NonBillableText");
        await _repo.DidNotReceive().UpdateOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateStripeCheckoutSessionAsync_TeamOrder_IsRefused()
    {
        var teamOrder = MakeOrderDto(
            counterpartyType: OrderCounterpartyType.Team,
            balanceEur: 0m);

        var result = await _service.CreateStripeCheckoutSessionAsync(teamOrder, 10m, "https://x");
        result.ErrorKey.Should().Be("Store_NonBillableText");
        result.SessionUrl.Should().BeNull();
    }

    [HumansFact]
    public async Task CompletedCheckout_TeamOrder_Throws()
    {
        var orderId = Guid.NewGuid();
        var teamOrder = new Order { Id = orderId, TeamId = Guid.NewGuid(), CampSeasonId = null, Year = 2026 };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(teamOrder);
        _repo.StripePaymentIntentExistsAsync("pi_x", Arg.Any<CancellationToken>()).Returns(false);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.HandleStripeCheckoutWebhookEventAsync(new StoreCheckoutWebhookEvent(
                "evt_team", StoreCheckoutEventKind.CheckoutSessionCompleted,
                new StoreCheckoutSessionData("cs_team", orderId, "pi_x", 10m, PaymentStatus: "paid"))));
        ex.Message.Should().Contain("non-billable");
    }

    [HumansFact]
    public async Task AddLineAsync_OrderYearZero_BackfillsYear()
    {
        var orderId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var product = new Product
        {
            Id = Guid.NewGuid(),
            Year = 2025,
            EventSettingsId = eventId,
            IsActive = true,
            OrderableUntil = new LocalDate(2026, 12, 31),
            UnitPriceEur = 10m,
            VatRatePercent = 21m,
        };
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = seasonId,
            TeamId = null,
            Year = 0,
            State = OrderState.Open,
        };
        _repo.GetOrderByIdAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);
        _repo.GetProductByIdAsync(product.Id, Arg.Any<CancellationToken>()).Returns(product);
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(seasonId, Guid.NewGuid(), 2025, null,
                "Camp X", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
                YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null)
            { EventSettingsId = eventId });

        _repo.AddLineAsync(Arg.Any<OrderLine>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            order.Year.Should().Be(2025, "the legacy year must be resolved before the line write");
            return Task.CompletedTask;
        });

        var result = await _service.As(Caller, Guid.NewGuid()).AddLineAsync(orderId, product.Id, 1);
        result.Succeeded.Should().BeTrue();

        await _repo.Received(1).UpdateOrderAsync(
            Arg.Is<Order>(o => o.Year == 2025),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderYearBackfilled,
            StoreAuditSubjectTypes.Order,
            orderId,
            Arg.Any<string>(),
            Arg.Any<Guid>(),
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    [HumansFact]
    public async Task GetIndexDataAsync_Coordinator_ListsDepartmentsWithCamps()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var subteamId = Guid.NewGuid();
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>
            {
                [deptId] = MakeDepartment(deptId, "Build", userId),
                // sub-team the user coordinates — must NOT appear in the index
                [subteamId] = MakeDepartment(subteamId, "Build Sub", userId, parentTeamId: deptId),
            });
        // A department holding reaches its sub-teams; the index still lists departments only.
        _permissions.GetOwnersAsync(StorePermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([new Owner(TeamOwner.Kind, deptId), new Owner(TeamOwner.Kind, subteamId)]);
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        _repo.GetOrdersForTeamsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(new[] { deptId })),
                Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([new Order
            {
                Id = orderId, TeamId = deptId, Year = 2026,
                Lines = { new() { Id = Guid.NewGuid(), ProductId = productId, Qty = 2, UnitPriceSnapshot = 10m } },
            }]);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns(new List<Product>());

        var data = await MemberIndexAsync(userId);

        data.Counterparties.Should().HaveCount(1);
        data.Counterparties[0].CounterpartyType.Should().Be(OrderCounterpartyType.Team);
        data.Counterparties[0].CounterpartyId.Should().Be(deptId);
        var order = data.Counterparties[0].Orders.Should().ContainSingle().Subject;
        order.Id.Should().Be(orderId);
        order.CounterpartyDisplayName.Should().Be("Build");
        order.BalanceEur.Should().Be(20m);
    }

    [HumansFact]
    public async Task GetIndexDataAsync_UncoordinatedDepartments_AreIgnored()
    {
        var userId = Guid.NewGuid();
        var otherDeptId = Guid.NewGuid();
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>
            {
                [otherDeptId] = MakeDepartment(otherDeptId, "Other", coordinatorUserId: Guid.NewGuid()),
            });
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns(new List<Product>());

        var data = await MemberIndexAsync(userId);

        data.Counterparties.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetIndexDataAsync_PrivilegedReader_ListsAllDepartments()
    {
        var otherDeptId = Guid.NewGuid();
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>
            {
                [otherDeptId] = MakeDepartment(otherDeptId, "Other", coordinatorUserId: Guid.NewGuid()),
            });
        _repo.GetOrderForTeamAsync(otherDeptId, Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns((Order?)null);
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns(new List<Product>());

        var data = await _service.As(Caller, Guid.NewGuid()).GetIndexDataAsync();

        data.Counterparties.Should().ContainSingle(c =>
            c.CounterpartyType == OrderCounterpartyType.Team && c.CounterpartyId == otherDeptId);
    }

    [HumansFact]
    public async Task GetStoreSummaryAsync_TeamOrders_MergedIntoCounterparties()
    {
        var deptId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        _campService.GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>
            {
                [deptId] = MakeDepartment(deptId, "Kitchen", Guid.NewGuid()),
            });
        _repo.GetAllProductsForEventAsync(Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>()).Returns([
            new Product {
                Id = productId, Year = 2026, Name = "Tent", Description = "x",
                UnitPriceEur = 10m, VatRatePercent = 0m,
                OrderableUntil = new LocalDate(2026,12,31), IsActive = true, },
        ]);
        _repo.GetOrdersForTeamsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(deptId)),
                Arg.Is<StoreEventKey>(k => k.Year == 2026), Arg.Any<CancellationToken>())
            .Returns([new Order {
                Id = orderId, TeamId = deptId, Year = 2026, State = OrderState.Open,
                Lines = { new OrderLine {
                    Id = Guid.NewGuid(), OrderId = orderId, ProductId = productId,
                    Qty = 7, UnitPriceSnapshot = 10m, VatRateSnapshot = 0m, },}, }]);

        var result = await _service.GetStoreSummaryAsync(null);

        result.ByCounterparty.Should().ContainSingle(r =>
            r.CounterpartyType == OrderCounterpartyType.Team
            && r.OrderId == orderId
            && r.CounterpartyName == "Kitchen"
            && r.PaymentsTotalEur == 0m
            && r.BalanceEur == 0m);
        result.ByItem.Single(i => i.ProductId == productId).TotalQty.Should().Be(7);
        result.CrossTab.Counterparties.Should().ContainSingle(r =>
            r.CounterpartyType == OrderCounterpartyType.Team
            && r.CounterpartyName == "Kitchen"
            && r.QtyByProduct[productId] == 7);
    }

    private static TeamInfo MakeDepartment(
        Guid teamId,
        string name,
        Guid coordinatorUserId,
        Guid? parentTeamId = null)
    {
        return new TeamInfo(
            Id: teamId,
            Name: name,
            Description: null,
            Slug: name.ToLowerInvariant(),
            IsActive: true,
            IsSystemTeam: false,
            SystemTeamType: SystemTeamType.None,
            RequiresApproval: false,
            IsPublicPage: true,
            IsHidden: false,
            IsPromotedToDirectory: false,
            CreatedAt: Instant.FromUtc(2026, 1, 1, 0, 0),
            Members: [new TeamMemberInfo(Guid.NewGuid(), coordinatorUserId, "Coordinator", null,
                TeamMemberRole.Coordinator, Instant.FromUtc(2026, 1, 1, 0, 0))],
            ParentTeamId: parentTeamId);
    }

    [HumansFact]
    public async Task DeleteOrderAsync_ZeroBalance_RemovesWithAudit()
    {
        var orderId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order { Id = orderId, CampSeasonId = Guid.NewGuid(), Year = 2026 });

        await _service.As(Caller, actor).DeleteOrderAsync(orderId);

        await _repo.Received(1).DeleteOrderAsync(orderId, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderDeleted, StoreAuditSubjectTypes.Order, orderId,
            Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task DeleteOrderAsync_NonzeroBalance_IsRejected()
    {
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = Guid.NewGuid(),
                        Qty = 1, UnitPriceSnapshot = 10m, VatRateSnapshot = 0m, },
            },
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(orderId);
        refusal.Succeeded.Should().BeFalse();
        refusal.Refusal.Should().NotBeNullOrEmpty();

        await _repo.DidNotReceive().DeleteOrderAsync(orderId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteOrderAsync_PaidInFull_IsRejected()
    {
        // Paid in full reads zero-balance; deleting it would cascade the money records away.
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = Guid.NewGuid(),
                        Qty = 1, UnitPriceSnapshot = 10m, VatRateSnapshot = 0m, },
            },
            Payments = new List<Payment>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, AmountEur = 10m,
                        MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid, StripePaymentIntentId = "pi_paid", },
            },
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(orderId);
        refusal.Succeeded.Should().BeFalse();
        refusal.Refusal.Should().NotBeNullOrEmpty();

        await _repo.DidNotReceive().DeleteOrderAsync(orderId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public Task DeleteOrderAsync_PendingPaymentOnly_IsRejected() =>
        AssertDeleteRefusedWithOnlyPaymentAsync(PaymentStatus.Pending);

    [HumansFact]
    public Task DeleteOrderAsync_FailedPaymentOnly_IsRejected() =>
        AssertDeleteRefusedWithOnlyPaymentAsync(PaymentStatus.Failed);

    private async Task AssertDeleteRefusedWithOnlyPaymentAsync(PaymentStatus status)
    {
        // Only Paid counts toward the balance, so an order holding only a Pending or Failed row
        // reads zero — the row itself still has to survive.
        var orderId = Guid.NewGuid();
        var order = new Order
        {
            Id = orderId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            Payments = new List<Payment>
            {
                new() { Id = Guid.NewGuid(), OrderId = orderId, AmountEur = 10m,
                        MethodName = PaymentMethod.Stripe, Status = status, StripePaymentIntentId = "pi_x", },
            },
        };
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>()).Returns(order);

        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(orderId);
        refusal.Succeeded.Should().BeFalse();
        refusal.Refusal.Should().NotBeNullOrEmpty();

        await _repo.DidNotReceive().DeleteOrderAsync(orderId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteOrderAsync_InvoicedOrder_IsRejected()
    {
        // A paid, issued order reads zero-balance, but its store_invoices row references it under a
        // restrictive foreign key — the delete has to be refused here, not at the database.
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns(new Order
            {
                Id = orderId,
                CampSeasonId = Guid.NewGuid(),
                Year = 2026,
                State = OrderState.InvoiceIssued,
                IssuedInvoiceId = Guid.NewGuid(),
            });

        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(orderId);
        refusal.Succeeded.Should().BeFalse();
        refusal.Refusal.Should().NotBeNullOrEmpty();

        await _repo.DidNotReceive().DeleteOrderAsync(orderId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteOrderAsync_OrderNotFound_IsRefused()
    {
        var orderId = Guid.NewGuid();
        _repo.GetOrderWithLinesAsync(orderId, Arg.Any<CancellationToken>())
            .Returns((Order?)null);

        var refusal = await _service.As(Caller, Guid.NewGuid()).DeleteOrderAsync(orderId);
        refusal.Succeeded.Should().BeFalse();
        refusal.Refusal.Should().NotBeNullOrEmpty();
    }

    [HumansFact]
    public async Task CreateOrderAsync_SeasonHasOrder_IsRefused()
    {
        var seasonId = Guid.NewGuid();
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(seasonId, Guid.NewGuid(), 2026, null,
                "Camp X", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
                YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null));
        _repo.GetOrdersForCampSeasonAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new List<Order>
            {
                new() { Id = Guid.NewGuid(), CampSeasonId = seasonId, Year = 2026 },
            });

        var result = await _service.As(Caller, Guid.NewGuid()).CreateOrderAsync(seasonId);
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_CampOrderExists");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateOrderAsync_SeasonHasYearZeroOrder_IsRefused()
    {
        // A CampSeason is a (camp, year) pair, so the only order a year comparison can miss is one
        // that pre-dates the Year column. AddLine backfills those lazily — an order with no lines
        // stays at 0 forever, and the create guard must not hand its season a second order.
        var seasonId = Guid.NewGuid();
        _campService.GetCampSeasonByIdAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(seasonId, Guid.NewGuid(), 2026, null,
                "Camp X", string.Empty, string.Empty, [], CampSeasonStatus.Pending,
                YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null));
        _repo.GetOrdersForCampSeasonAsync(seasonId, Arg.Any<CancellationToken>())
            .Returns(new List<Order>
            {
                new() { Id = Guid.NewGuid(), CampSeasonId = seasonId, Year = 0 },
            });

        var result = await _service.As(Caller, Guid.NewGuid()).CreateOrderAsync(seasonId);
        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Store_CampOrderExists");
        result.CreatedId.Should().BeNull();
        await _repo.DidNotReceive().AddOrderAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());
    }

    private static OrderDto MakeOrderDto(
        OrderCounterpartyType counterpartyType,
        decimal balanceEur)
    {
        return new OrderDto(
            Id: Guid.NewGuid(),
            CampSeasonId: counterpartyType == OrderCounterpartyType.Camp ? Guid.NewGuid() : null,
            TeamId: counterpartyType == OrderCounterpartyType.Team ? Guid.NewGuid() : null,
            CounterpartyType: counterpartyType,
            CounterpartyDisplayName: counterpartyType.ToString(),
            Year: 2026,
            State: OrderState.Open,
            CounterpartyName: null,
            CounterpartyVatId: null,
            CounterpartyAddress: null,
            CounterpartyCountryCode: null,
            CounterpartyEmail: null,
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

    private Task<IndexData> MemberIndexAsync(Guid userId)
    {
        _callerRoles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(false);
        return _service.As(Caller, userId).GetIndexDataAsync();
    }
}
