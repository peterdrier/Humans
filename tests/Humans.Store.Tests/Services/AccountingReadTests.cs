using Humans.Audit.Contracts;
using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.Base.Helpers;
using Humans.Camps.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Humans.Store.Services;
using Humans.Teams.Contracts;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Store.Tests.Services;

/// <summary>
/// The accounting export behind <c>/api/backdoor/store</c>: every
/// line of the year's camp and team orders priced as the admin summary prices them, and
/// every settled camp payment. Camp and team labels are stitched here, not by the caller.
/// </summary>
public class AccountingReadTests
{
    private FakeCurrentUserContext Caller { get; } = new();

    private static readonly Guid SeasonId = Guid.NewGuid();
    private static readonly Guid DeptId = Guid.NewGuid();
    private static readonly Guid IceId = Guid.NewGuid();
    private static readonly Guid PalletId = Guid.NewGuid();
    private static readonly Guid CampOrderId = Guid.NewGuid();
    private static readonly Guid TeamOrderId = Guid.NewGuid();

    private readonly IStoreRepository _repo = Substitute.For<IStoreRepository>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly IAuditViewerService _auditViewer = Substitute.For<IAuditViewerService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly Service _reader;

    public AccountingReadTests()
    {
        _reader = new Service(
            _repo, _audit, _auditViewer, _camps, _teams, Substitute.For<Humans.Permissions.Contracts.IPermissionService>(), new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0)), _settings, Substitute.For<Humans.Stripe.Contracts.IStripeService>(),
            new CatalogService(_repo, _audit, new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0)), Substitute.For<Humans.Holded.Contracts.IHoldedService>(), new StoreEvents(_settings, new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0))), TestStoreCaller.Create(Caller), Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogService>.Instance),
            new StoreEvents(_settings, new FakeClock(Instant.FromUtc(2026, 9, 1, 12, 0))), TestStoreCaller.Create(Caller), Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);

        var burn = BurnFixtures.Burn(year: 2026);
        _settings.GetActiveEventSettings().Returns(burn);
        _settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([burn]);
        _camps.GetCampsForYearAsync(2026, Arg.Any<CancellationToken>()).Returns([MakeCampInfo(SeasonId, "Camp Alpha")]);
        _camps.GetCampsForEventAsync(burn.Id, Arg.Any<CancellationToken>()).Returns([MakeCampInfo(SeasonId, "Camp Alpha")]);
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo> { [DeptId] = MakeTeam(DeptId, "Ice Crew") });

        // Live catalog for 2026: ice was repriced after the camp line was added.
        var ice = new Product
        {
            Id = IceId,
            Year = 2026,
            Name = "Ice",
            Description = "x",
            UnitPriceEur = 4m,
            VatRatePercent = 10m,
            HoldedRevenueAccountNum = 75900002,
            HoldedTransferAccountNum = 62990002,
            OrderableUntil = new LocalDate(2026, 12, 31),
            IsActive = true,
        };
        var pallet = new Product
        {
            Id = PalletId,
            Year = 2026,
            Name = "Pallet",
            Description = "x",
            UnitPriceEur = 10m,
            VatRatePercent = 21m,
            DepositAmountEur = 5m,
            OrderableUntil = new LocalDate(2026, 12, 31),
            IsActive = true,
        };
        _repo.GetAllProductsForYearAsync(2026, Arg.Any<CancellationToken>()).Returns([ice, pallet]);
        _repo.GetAllProductsForEventAsync(Arg.Any<StoreEventKey>(), Arg.Any<CancellationToken>()).Returns([ice, pallet]);
        _repo.GetProductsByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([ice, pallet]);
        _repo.GetInvoicesForOrdersAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _repo.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new StoreSettings());

        var campOrder = new Order
        {
            Id = CampOrderId,
            CampSeasonId = SeasonId,
            Year = 2026,
            State = OrderState.Open,
            CounterpartyName = "Alpha SL",
            CounterpartyVatId = "B12345678",
            CounterpartyCountryCode = "ES",
            Lines =
            {
                new OrderLine { Id = Guid.NewGuid(), OrderId = CampOrderId, ProductId = IceId, Qty = 3, UnitPriceSnapshot = 3m, VatRateSnapshot = 10m, AddedAt = Instant.FromUtc(2026, 6, 1, 0, 0) },
                new OrderLine { Id = Guid.NewGuid(), OrderId = CampOrderId, ProductId = PalletId, Qty = 2, UnitPriceSnapshot = 10m, VatRateSnapshot = 21m, DepositAmountSnapshot = 5m, AddedAt = Instant.FromUtc(2026, 6, 2, 0, 0) },
            },
            Payments =
            {
                new Payment { Id = Guid.NewGuid(), OrderId = CampOrderId, AmountEur = 50m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid, StripePaymentIntentId = "pi_1", ReceivedAt = Instant.FromUtc(2026, 6, 3, 0, 0) },
                new Payment { Id = Guid.NewGuid(), OrderId = CampOrderId, AmountEur = -10m, MethodName = PaymentMethod.Manual, Status = PaymentStatus.Paid, ExternalRef = "refund-1", ReceivedAt = Instant.FromUtc(2026, 6, 4, 0, 0) },
                new Payment { Id = Guid.NewGuid(), OrderId = CampOrderId, AmountEur = 30m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Pending, StripePaymentIntentId = "pi_2", ReceivedAt = Instant.FromUtc(2026, 6, 5, 0, 0) },
                new Payment { Id = Guid.NewGuid(), OrderId = CampOrderId, AmountEur = 30m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Failed, StripePaymentIntentId = "pi_3", ReceivedAt = Instant.FromUtc(2026, 6, 6, 0, 0) },
            },
        };
        _repo.GetOrdersForCampSeasonsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(SeasonId)), Arg.Any<CancellationToken>())
            .Returns([campOrder]);

        var teamOrder = new Order
        {
            Id = TeamOrderId,
            TeamId = DeptId,
            Year = 2026,
            State = OrderState.Open,
            Lines = { new OrderLine { Id = Guid.NewGuid(), OrderId = TeamOrderId, ProductId = IceId, Qty = 5, UnitPriceSnapshot = 3m, VatRateSnapshot = 10m } },
        };
        _repo.GetOrdersForTeamsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(DeptId)), Arg.Any<StoreEventKey>(), Arg.Any<CancellationToken>())
            .Returns([teamOrder]);

        // The export selects by persisted Year, not through the counterparty.
        _repo.GetOrdersForYearAsync(2026, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([campOrder, teamOrder]);
    }

    [HumansFact]
    public async Task OrderLines_CampOrTeamOrder_HaveLabels()
    {
        var lines = await _reader.GetOrderLinesAsync(2026);

        lines.Should().HaveCount(3);
        lines.Where(l => l.OrderId == CampOrderId).Should().AllSatisfy(l =>
        {
            l.CounterpartyType.Should().Be(OrderCounterpartyType.Camp);
            l.CounterpartyLabel.Should().Be("Camp Alpha");
            l.CounterpartyName.Should().Be("Alpha SL");
            l.CounterpartyVatId.Should().Be("B12345678");
            l.CounterpartyCountryCode.Should().Be("ES");
            l.Year.Should().Be(2026);
        });
        var team = lines.Single(l => l.OrderId == TeamOrderId);
        team.CounterpartyType.Should().Be(OrderCounterpartyType.Team);
        team.CounterpartyLabel.Should().Be("Ice Crew");
        team.CounterpartyName.Should().BeNull();
        team.ProductName.Should().Be("Ice");
        team.HoldedRevenueAccountNum.Should().Be(75900002);
        team.TeamId.Should().Be(DeptId);
        team.HoldedTransferAccountNum.Should().Be(62990002);
    }

    [HumansFact]
    public async Task OrderLines_Gross_SumsToOrderTotal()
    {

        var lines = await _reader.GetOrderLinesAsync(2026);
        var summary = await _reader.GetStoreSummaryAsync(null);

        // Open orders reprice to the live catalog: ice is 4 now, not the 3 snapshotted.
        var ice = lines.Single(l => l.OrderId == CampOrderId && l.ProductId == IceId);
        ice.UnitPrice.Should().Be(4m);
        ice.SnapshotUnitPrice.Should().Be(3m);
        ice.VatRatePercent.Should().Be(10m);
        ice.LineNet.Should().Be(12m);
        ice.LineVat.Should().Be(1.20m);
        ice.DepositAmount.Should().Be(0m);
        ice.LineGross.Should().Be(13.20m);

        var pallet = lines.Single(l => l.OrderId == CampOrderId && l.ProductId == PalletId);
        pallet.LineNet.Should().Be(20m);
        pallet.LineVat.Should().Be(4.20m);
        pallet.DepositAmount.Should().Be(10m);
        pallet.LineGross.Should().Be(34.20m);

        foreach (var order in summary.ByCounterparty)
            lines.Where(l => l.OrderId == order.OrderId).Sum(l => l.LineGross).Should().Be(order.TotalDueEur);
    }

    [HumansFact]
    public async Task OrderLines_IssuedOrder_CarryInvoiceNumber()
    {
        _repo.GetInvoicesForOrdersAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(CampOrderId)), Arg.Any<CancellationToken>())
            .Returns([new Invoice { Id = Guid.NewGuid(), OrderId = CampOrderId, HoldedDocId = "h1", HoldedDocNumber = "F-2026-0007" }]);
        var campOrder = (await _repo.GetOrdersForCampSeasonsAsync([SeasonId], CancellationToken.None))[0];
        campOrder.State = OrderState.InvoiceIssued;
        campOrder.IssuedInvoiceId = Guid.NewGuid();

        var lines = await _reader.GetOrderLinesAsync(2026);

        var ice = lines.Single(l => l.OrderId == CampOrderId && l.ProductId == IceId);
        ice.OrderState.Should().Be(OrderState.InvoiceIssued);
        ice.IssuedInvoiceNumber.Should().Be("F-2026-0007");
        ice.UnitPrice.Should().Be(3m, "an issued order is frozen at its snapshots");
        lines.Single(l => l.OrderId == TeamOrderId).IssuedInvoiceNumber.Should().BeNull();
    }

    [HumansFact]
    public async Task Payments_PaidOnly_RefundsAreNegative()
    {
        var payments = await _reader.GetPaymentsAsync(2026);

        payments.Should().HaveCount(2, "Pending and Failed rows are not money");
        payments.Should().AllSatisfy(p =>
        {
            p.OrderId.Should().Be(CampOrderId);
            p.CounterpartyType.Should().Be(OrderCounterpartyType.Camp);
            p.CounterpartyLabel.Should().Be("Camp Alpha");
            p.Year.Should().Be(2026);
        });
        var stripe = payments.Single(p => string.Equals(p.StripePaymentIntentId, "pi_1", StringComparison.Ordinal));
        stripe.AmountEur.Should().Be(50m);
        stripe.Method.Should().Be("Stripe");
        var refund = payments.Single(p => string.Equals(p.ExternalRef, "refund-1", StringComparison.Ordinal));
        refund.AmountEur.Should().Be(-10m);
        refund.Method.Should().Be("Manual");
        refund.StripePaymentIntentId.Should().BeNull();
    }

    [HumansFact]
    public async Task OrderLines_DeletedCamp_StillExported()
    {
        // The camp is gone (seasons cascade; Store keeps the bare CampSeasonId), so it is
        // absent from GetCampsForYearAsync — the order must still appear, unlabeled.
        var orphanId = Guid.NewGuid();
        var orphan = new Order
        {
            Id = orphanId,
            CampSeasonId = Guid.NewGuid(),
            Year = 2026,
            State = OrderState.Open,
            Lines = { new OrderLine { Id = Guid.NewGuid(), OrderId = orphanId, ProductId = IceId, Qty = 1, UnitPriceSnapshot = 3m, VatRateSnapshot = 10m } },
            Payments = { new Payment { Id = Guid.NewGuid(), OrderId = orphanId, AmountEur = 4.40m, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid, StripePaymentIntentId = "pi_orphan" } },
        };
        _repo.GetOrdersForYearAsync(2026, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([orphan]);

        var line = (await _reader.GetOrderLinesAsync(2026)).Single();
        var payment = (await _reader.GetPaymentsAsync(2026)).Single();

        line.OrderId.Should().Be(orphanId);
        line.CounterpartyType.Should().Be(OrderCounterpartyType.Camp);
        line.CounterpartyLabel.Should().Be("(unknown camp)");
        payment.StripePaymentIntentId.Should().Be("pi_orphan");
        payment.CounterpartyLabel.Should().Be("(unknown camp)");
    }

    [HumansFact]
    public async Task Read_EmptyYear_ReturnsNoRows()
    {
        _camps.GetCampsForYearAsync(2025, Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetAllProductsForYearAsync(2025, Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetOrdersForYearAsync(2025, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([]);

        (await _reader.GetOrderLinesAsync(2025)).Should().BeEmpty();
        (await _reader.GetPaymentsAsync(2025)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task OrderHistory_Order_HasAuditPlusPriceChanges()
    {
        AuditEntry At(int day, AuditActionDefinition action, Guid subjectId) =>
            new(Guid.NewGuid(), Instant.FromUtc(2026, 6, day, 0, 0), action, null, null, "x", subjectId,
                null, null, null, null, null, null, null, action.Name);
        var removed = At(3, StoreAuditActions.StoreLineRemoved, Guid.NewGuid());
        var added = At(1, StoreAuditActions.StoreLineAdded, Guid.NewGuid());
        var iceRepriced = At(2, StoreAuditActions.StoreProductPriceChanged, IceId);
        var palletRepriced = At(4, StoreAuditActions.StoreProductPriceChanged, PalletId);
        _auditViewer.GetFilteredAsync(null, CampOrderId, null,
                Arg.Is<IReadOnlyList<string>?>(a => a!.Contains(StoreAuditActions.StorePaymentDeleted.Name)),
                Arg.Any<int>(), true, Arg.Any<CancellationToken>())
            .Returns([removed, added]);
        _auditViewer.GetFilteredAsync("StoreProduct", IceId, null, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<int>(),
                false, Arg.Any<CancellationToken>())
            .Returns([iceRepriced]);
        _auditViewer.GetFilteredAsync("StoreProduct", PalletId, null, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<int>(),
                false, Arg.Any<CancellationToken>())
            .Returns([palletRepriced]);

        var actor = Guid.NewGuid();
        var history = await _reader.As(Caller, actor).GetOrderHistoryAsync(2026);

        history.Where(h => h.OrderId == CampOrderId).Select(h => h.Description).Should().Equal(
            "StoreLineAdded", "StoreProductPriceChanged", "StoreLineRemoved", "StoreProductPriceChanged");
        history.Where(h => h.OrderId == TeamOrderId).Should().ContainSingle()
            .Which.OccurredAt.Should().Be(iceRepriced.OccurredAt);
        history.Should().AllSatisfy(h => h.Year.Should().Be(2026));
        await _audit.Received(1).LogAsync(
            StoreAuditActions.StoreOrderHistoryExported, Arg.Any<string>(), Guid.Empty,
            Arg.Is<string>(d => d.Contains("5 entries")), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CampInvoicing_CampOrder_PublishesInternalRead()
    {
        var reader = _reader.As(Caller, Guid.NewGuid());

        var internalRow = (await reader.GetCampInvoicingAsync(2026)).Single();
        var published = (await ((IStoreAccountingRead)reader).GetCampInvoicingAsync(2026)).Single();

        published.Should().Be(new AccountingCampInvoicingDto(
            2026, CampOrderId, "Camp Alpha", OrderState.Open, internalRow.Total, internalRow.Balance,
            internalRow.Refusal, internalRow.CreatedAt));
        published.BalanceEur.Should().Be(7.40m, "the camp still owes: positive");
    }

    [HumansFact]
    public async Task CampInvoicing_IbanInCampName_IsMasked()
    {
        const string iban = "ES9121000418450200051332";
        _camps.GetCampsForYearAsync(2026, Arg.Any<CancellationToken>()).Returns([MakeCampInfo(SeasonId, $"Camp {iban}")]);

        var row = (await ((IStoreAccountingRead)_reader.As(Caller, Guid.NewGuid())).GetCampInvoicingAsync(2026)).Single();

        row.CampName.Should().Be(IbanFormatter.MaskAllIn($"Camp {iban}")).And.NotContain(iban);
    }

    [HumansFact]
    public async Task CampInvoicing_NotStoreAdmin_IsDenied()
    {
        var act = () => ((IStoreAccountingRead)_reader.As(Caller, null)).GetCampInvoicingAsync(2026);

        await act.Should().ThrowAsync<Humans.Base.Authorization.AccessDeniedException>();
    }

    private static CampInfo MakeCampInfo(Guid seasonId, string name)
    {
        var campId = Guid.NewGuid();
        return new CampInfo(
            campId, "alpha", "camp@example.com", "+34600000000", IsSwissCamp: false, TimesAtNowhere: 0,
            Seasons:
            [
                new CampSeasonInfo(
                    seasonId, campId, 2026, null, name, string.Empty, string.Empty, [],
                    CampSeasonStatus.Active, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
                    0, null, null, null, 0, null, null),
            ]);
    }

    private static TeamInfo MakeTeam(Guid teamId, string name) =>
        new(
            Id: teamId, Name: name, Description: null, Slug: name.ToLowerInvariant(),
            IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None, RequiresApproval: false,
            IsPublicPage: true, IsHidden: false, IsPromotedToDirectory: false,
            CreatedAt: Instant.FromUtc(2026, 1, 1, 0, 0), Members: new List<TeamMemberInfo>());
}
