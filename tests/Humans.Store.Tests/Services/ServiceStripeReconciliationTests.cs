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
using Humans.Holded.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Store.Tests.Services;

public class ServiceStripeReconciliationTests
{
    private FakeCurrentUserContext Caller { get; } = new();

    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISettingsService _shifts = Substitute.For<ISettingsService>();
    private readonly IStripeService _stripe = Substitute.For<IStripeService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 6, 4, 12, 0));
    private readonly IHoldedService _holded = Substitute.For<IHoldedService>();
    private readonly Service _service;

    public ServiceStripeReconciliationTests()
    {
        var storeBurn = BurnFixtures.Burn(year: 2026, timeZoneId: "Europe/Madrid");
        _shifts.GetActiveEventSettings().Returns(storeBurn);
        _shifts.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([storeBurn]);
        // Mapping-chain stubs so GetOrderAsync resolves without throwing.
        _repo.GetAllProductsForEventAsync(Arg.Any<StoreEventKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<Product>());
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<Product>());
        _service = new Service(
            _repo, _audit, Substitute.For<IAuditViewerService>(), _campService, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), _clock, _shifts, _stripe,
            new CatalogService(_repo, _audit, _clock, _holded, new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<CatalogService>.Instance),
            new StoreEvents(_shifts, _clock), TestStoreCaller.Create(Caller), NullLogger<Service>.Instance);
    }

    private static Order CampOrder(Guid id) => new()
    {
        Id = id,
        CampSeasonId = Guid.NewGuid(),
        TeamId = null,
        Year = 2026,
        State = OrderState.Open,
        Lines = [],
        Payments = [],
    };

    private static Order TeamOrder(Guid id) => new()
    {
        Id = id,
        CampSeasonId = null,
        TeamId = Guid.NewGuid(),
        Year = 2026,
        State = OrderState.Open,
        Lines = [],
        Payments = [],
    };

    private static StoreCheckoutSessionData Session(
        string sessionId, Guid? orderId, string? pi, decimal? amount, string status) =>
        new(sessionId, orderId, pi, amount, status, Instant.FromUtc(2026, 6, 1, 9, 0));

    [HumansFact]
    public async Task GetStripeReconciliationAsync_Sessions_EachClassified()
    {
        var recordedOrder = Guid.NewGuid();
        var missingOrder = Guid.NewGuid();
        var teamOrder = Guid.NewGuid();

        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            Session("cs_recorded", recordedOrder, "pi_recorded", 100m, "paid"),
            Session("cs_missing", missingOrder, "pi_missing", 1800m, "paid"),
            Session("cs_team", teamOrder, "pi_team", 50m, "paid"),
            Session("cs_nometa", null, "pi_nometa", 75m, "paid"),
            Session("cs_unpaid", missingOrder, null, 200m, "unpaid"),
        });
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_recorded", recordedOrder, 100m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Paid),
        });
        _repo.GetOrderWithLinesAsync(recordedOrder, Arg.Any<CancellationToken>()).Returns(CampOrder(recordedOrder));
        _repo.GetOrderWithLinesAsync(missingOrder, Arg.Any<CancellationToken>()).Returns(CampOrder(missingOrder));
        _repo.GetOrderWithLinesAsync(teamOrder, Arg.Any<CancellationToken>()).Returns(TeamOrder(teamOrder));

        var report = await _service.GetStripeReconciliationAsync();

        report.Rows.Should().Contain(r => r.PaymentIntentId == "pi_recorded" && r.Status == StripeReconciliationStatus.Recorded);
        report.Rows.Should().Contain(r => r.PaymentIntentId == "pi_missing" && r.Status == StripeReconciliationStatus.Missing);
        report.Rows.Should().Contain(r => r.PaymentIntentId == "pi_team" && r.Status == StripeReconciliationStatus.Unmatched);
        report.Rows.Should().Contain(r => r.PaymentIntentId == "pi_nometa" && r.Status == StripeReconciliationStatus.Unmatched);
        report.Rows.Should().Contain(r => r.PaymentIntentId == null && r.OrderId == missingOrder && r.AmountEur == 200m && r.Status == StripeReconciliationStatus.Unpaid);
        report.MissingCount.Should().Be(1);
        report.MissingTotalEur.Should().Be(1800m);
    }

    [HumansFact]
    public async Task GetStripeReconciliationAsync_PendingLocalRow_IsRecordedPending()
    {
        var order = Guid.NewGuid();
        // Stripe shows the session as paid, but the local row is still Pending (the
        // async_payment_succeeded webhook hasn't landed) — must not present as plain Recorded.
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            Session("cs_pending", order, "pi_pending", 100m, "paid"),
        });
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_pending", order, 100m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Pending),
        });
        _repo.GetOrderWithLinesAsync(order, Arg.Any<CancellationToken>()).Returns(CampOrder(order));

        var report = await _service.GetStripeReconciliationAsync();

        report.Rows.Should().ContainSingle()
            .Which.Status.Should().Be(StripeReconciliationStatus.RecordedPending);
        report.RecordedCount.Should().Be(0);
        report.RecordedPendingCount.Should().Be(1);
        report.MissingCount.Should().Be(0);
    }

    [HumansFact]
    public async Task GetStripeReconciliationAsync_FailedLocalPayment_IsNotReconciled()
    {
        var order = Guid.NewGuid();
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            Session("cs_failed", order, "pi_failed", 100m, "paid"),
        });
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_failed", order, 100m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Failed),
        });
        _repo.GetOrderWithLinesAsync(order, Arg.Any<CancellationToken>()).Returns(CampOrder(order));

        var report = await _service.GetStripeReconciliationAsync();

        report.Rows.Should().ContainSingle().Which.Status.Should().Be(StripeReconciliationStatus.RecordedFailed,
            "a failed payment contributes nothing to the balance even when Stripe reports it as paid");
        report.RecordedCount.Should().Be(0);
        report.MissingCount.Should().Be(0, "a conflicting existing payment must not be automatically recorded again");
    }

    [HumansFact]
    public async Task GetStripeReconciliationAsync_PaymentAbsentFromStripe_IsOrphan()
    {
        var order = Guid.NewGuid();
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>());
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_orphan", order, 500m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Paid),
        });
        _repo.GetOrderWithLinesAsync(order, Arg.Any<CancellationToken>()).Returns(CampOrder(order));

        var report = await _service.GetStripeReconciliationAsync();

        report.Orphans.Should().ContainSingle()
            .Which.Should().Match<StripeOrphanPayment>(o => o.PaymentIntentId == "pi_orphan" && o.AmountEur == 500m);
        report.Rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetStripeReconciliationAsync_Health_FlagsSurfaced()
    {
        _stripe.IsStoreWebhookConfigured.Returns(false);
        _stripe.IsStoreCheckoutConfigured.Returns(true);
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>());
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>());

        var report = await _service.GetStripeReconciliationAsync();

        report.IsReconciled.Should().BeTrue();
        report.WebhookConfigured.Should().BeFalse();
        report.CheckoutConfigured.Should().BeTrue();
        report.StripeQueried.Should().BeTrue();
    }

    [HumansFact]
    public async Task GetStripeReconciliationAsync_StripeUnavailable_HidesOrphans()
    {
        var order = Guid.NewGuid();
        // Stripe could not be queried (key unset or missing read scope) → null, not empty list.
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<StoreCheckoutSessionData>?)null);
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_x", order, 500m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Paid),
        });

        var report = await _service.GetStripeReconciliationAsync();

        report.StripeQueried.Should().BeFalse();
        report.IsReconciled.Should().BeFalse();
        report.Orphans.Should().BeEmpty(); // recorded payment is NOT false-flagged as an orphan
        report.Rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task RecordMissingStripePaymentsAsync_PaidMatchedUnrecorded_OnlyThoseRecorded()
    {
        var missingOrder = Guid.NewGuid();
        var recordedOrder = Guid.NewGuid();
        var teamOrder = Guid.NewGuid();
        var actor = Guid.NewGuid();

        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            Session("cs_missing", missingOrder, "pi_missing", 1800m, "paid"),
            Session("cs_recorded", recordedOrder, "pi_recorded", 100m, "paid"),  // already recorded → skip
            Session("cs_team", teamOrder, "pi_team", 50m, "paid"),               // non-billable → skip
            Session("cs_unpaid", missingOrder, "pi_unpaid", 200m, "unpaid"),     // not paid → skip
        });
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>
        {
            new("pi_recorded", recordedOrder, 100m, Instant.FromUtc(2026, 5, 1, 0, 0), PaymentStatus.Paid),
        });
        _repo.GetOrderByIdAsync(missingOrder, Arg.Any<CancellationToken>()).Returns(CampOrder(missingOrder));
        _repo.GetOrderByIdAsync(teamOrder, Arg.Any<CancellationToken>()).Returns(TeamOrder(teamOrder));

        var result = await _service.As(Caller, actor).RecordMissingStripePaymentsAsync();

        result.RecordedCount.Should().Be(1);
        result.TotalEur.Should().Be(1800m);
        await _repo.Received(1).AddPaymentAsync(
            Arg.Is<Payment>(p =>
                p.OrderId == missingOrder &&
                p.StripePaymentIntentId == "pi_missing" &&
                p.AmountEur == 1800m &&
                p.MethodName == PaymentMethod.Stripe),
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddPaymentAsync(
            Arg.Is<Payment>(p => p.StripePaymentIntentId == "pi_team" || p.StripePaymentIntentId == "pi_unpaid" || p.StripePaymentIntentId == "pi_recorded"),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StorePaymentsReconciled, "Store", Guid.Empty,
            Arg.Any<string>(), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RecordMissingStripePaymentsAsync_UnmatchedOrder_IsSkipped()
    {
        var ghostOrder = Guid.NewGuid();
        _stripe.ListStoreCheckoutSessionsAsync(Arg.Any<CancellationToken>()).Returns(new List<StoreCheckoutSessionData>
        {
            Session("cs_ghost", ghostOrder, "pi_ghost", 300m, "paid"),
        });
        _repo.GetRecordedStripePaymentsAsync(Arg.Any<CancellationToken>()).Returns(new List<RecordedStripePayment>());
        _repo.GetOrderByIdAsync(ghostOrder, Arg.Any<CancellationToken>()).Returns((Order?)null); // deleted/unknown

        var result = await _service.As(Caller, Guid.NewGuid()).RecordMissingStripePaymentsAsync();

        result.RecordedCount.Should().Be(0);
        await _repo.DidNotReceive().AddPaymentAsync(Arg.Any<Payment>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            StoreAuditActions.StorePaymentsReconciled, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }
}
