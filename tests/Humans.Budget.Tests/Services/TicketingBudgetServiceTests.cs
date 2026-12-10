using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Humans.Budget.Jobs;
using Microsoft.Extensions.Logging;
using NSubstitute.ExceptionExtensions;
using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Budget.Contracts;
using Humans.Budget.Data;
using Humans.Budget.Services;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Budget.Tests.Services;

/// <summary>
/// Unit tests for <see cref="TicketingBudgetService"/>.
/// Covers the ISO-week bucketing, exclusion of the current (not-yet-complete)
/// week, and delegation of Budget-owned mutations to <see cref="IBudgetManagement"/>.
/// Ticket reads are stubbed via NSubstitute; no DB involvement.
/// </summary>
public class TicketingBudgetServiceTests
{
    private readonly ITicketService _ticketService = Substitute.For<ITicketService>();
    private readonly IBudgetManagement _budgetService = Substitute.For<IBudgetManagement>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 3, 11, 9, 0)); // Wed 11 Mar 2026

    private readonly Guid _yearId = Guid.NewGuid();

    [HumansFact]
    public void Section_ScopedDi_ResolvesTicketingJob()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddScoped<ITicketingBudgetService>(_ => Substitute.For<ITicketingBudgetService>());
        services.AddScoped<IBudgetService>(_ => _budgetService);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<TicketingBudgetSyncJob>().Should().NotBeNull();
    }

    public TicketingBudgetServiceTests()
    {
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(
            new BudgetYearDetail(_yearId, "2026", "2026", BudgetYearStatus.Active, false, []));
    }

    private TicketingBudgetService CreateSut() =>
        new(_ticketService, _budgetService, _clock, NullLogger<TicketingBudgetService>.Instance);

    [HumansTheory]
    [InlineData(SyncBoundary.Year)]
    [InlineData(SyncBoundary.Sync)]
    public async Task TicketingSyncJob_PropagatesShutdownAtEveryBoundary(SyncBoundary boundary)
    {
        using var shutdown = new CancellationTokenSource();
        var logger = new CapturingLogger<TicketingBudgetSyncJob>();
        var bridge = Substitute.For<ITicketingBudgetService>();
        var year = new BudgetYearDetail(_yearId, "2026", "2026", BudgetYearStatus.Active, false, []);
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(call =>
        {
            shutdown.Cancel();
            if (boundary == SyncBoundary.Year)
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return year;
        });
        bridge.SyncActualsAsync(_yearId, null, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return 1;
        });
        var job = new TicketingBudgetSyncJob(bridge, _budgetService, logger);

        var error = await Record.ExceptionAsync(() => job.ExecuteAsync(shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>().Which.CancellationToken.Should().Be(shutdown.Token);
        _ = _budgetService.Received(1).GetActiveYearAsync(shutdown.Token);
        logger.Entries.Should().NotContain(entry => entry.Level == LogLevel.Error
            || entry.Message.Contains("completed", StringComparison.OrdinalIgnoreCase));
        if (boundary == SyncBoundary.Year)
            await bridge.DidNotReceiveWithAnyArgs().SyncActualsAsync(default, default);
        else
            await bridge.Received(1).SyncActualsAsync(_yearId, null, shutdown.Token);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TicketingSyncJob_Fault_Propagates(bool unrelatedCancellation)
    {
        var failure = unrelatedCancellation
            ? (Exception)new OperationCanceledException(new CancellationToken(true))
            : new IOException("Read unavailable");
        var bridge = Substitute.For<ITicketingBudgetService>();
        bridge.SyncActualsAsync(_yearId, null, Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        var logger = new CapturingLogger<TicketingBudgetSyncJob>();
        var job = new TicketingBudgetSyncJob(bridge, _budgetService, logger);

        var error = await Record.ExceptionAsync(() => job.ExecuteAsync());

        error.Should().BeSameAs(failure);
        logger.Entries.Should().NotContain(entry => entry.Message.Contains("completed", StringComparison.OrdinalIgnoreCase));
    }

    [HumansTheory]
    [InlineData(SyncBoundary.Year)]
    [InlineData(SyncBoundary.Orders)]
    [InlineData(SyncBoundary.Save)]
    public async Task SyncActuals_CancellationStopsAtTheReadOrAtomicSave(SyncBoundary boundary)
    {
        using var shutdown = new CancellationTokenSource();
        var year = new BudgetYearDetail(_yearId, "2026", "2026", BudgetYearStatus.Active, false, []);
        void Read(SyncBoundary name, CancellationToken token)
        {
            if (name != boundary) return;
            shutdown.Cancel();
            token.ThrowIfCancellationRequested();
        }
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(call =>
        {
            Read(SyncBoundary.Year, call.Arg<CancellationToken>());
            return year;
        });
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>()).Returns(call =>
        {
            Read(SyncBoundary.Orders, call.Arg<CancellationToken>());
            return [BuildOrder(Instant.FromUtc(2026, 3, 2, 8, 0), 100m, 2m, 1m, TicketAttendeeStatus.Valid)];
        });
        _budgetService.SyncTicketingActualsAsync(_yearId, Arg.Any<IReadOnlyList<TicketingWeeklyActualsInput>>(), null,
            Arg.Any<CancellationToken>()).Returns(call =>
        {
            Read(SyncBoundary.Save, call.Arg<CancellationToken>());
            return 1;
        });
        var logger = new CapturingLogger<TicketingBudgetService>();
        var service = new TicketingBudgetService(_ticketService, _budgetService, _clock, logger);

        var error = await Record.ExceptionAsync(() => service.SyncActualsAsync(_yearId, null, shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>().Which.CancellationToken.Should().Be(shutdown.Token);
        _ = _budgetService.Received(1).GetActiveYearAsync(shutdown.Token);
        logger.Entries.Should().NotContain(entry => entry.Level == LogLevel.Error);
        if (boundary != SyncBoundary.Save)
            await _budgetService.DidNotReceiveWithAnyArgs().SyncTicketingActualsAsync(default, default!, default);
        if (boundary != SyncBoundary.Year)
            logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Warning && entry.Exception == null);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncActuals_RealFaultsRemainErrors(bool unrelatedCancellation)
    {
        var failure = unrelatedCancellation
            ? (Exception)new OperationCanceledException(new CancellationToken(true))
            : new IOException("Read unavailable");
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        var logger = new CapturingLogger<TicketingBudgetService>();
        var service = new TicketingBudgetService(_ticketService, _budgetService, _clock, logger);

        var error = await Record.ExceptionAsync(() => service.SyncActualsAsync(_yearId, null));

        error.Should().BeSameAs(failure);
        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error && entry.Exception == failure);
    }

    [HumansFact]
    public async Task SyncActualsAsync_CurrentWeek_IsExcluded()
    {
        // "Now" is Wed 2026-03-11 → current ISO-week Monday is 2026-03-09 (excluded).
        // Two paid orders in the completed week of 2026-03-02 (Mon) .. 2026-03-08 (Sun),
        // one order in the current (incomplete) week → must be excluded.
        var inCompletedWeekA = Instant.FromUtc(2026, 3, 2, 8, 0);  // Mon
        var inCompletedWeekB = Instant.FromUtc(2026, 3, 7, 22, 30); // Sat
        var inCurrentWeek = Instant.FromUtc(2026, 3, 10, 7, 0);  // Tue (current week)

        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(inCompletedWeekA, 100m, 2m, 1m, TicketAttendeeStatus.Valid, TicketAttendeeStatus.CheckedIn),
                BuildOrder(inCompletedWeekB, 50m, 1.5m, 0.5m, TicketAttendeeStatus.Valid),
                BuildOrder(inCurrentWeek, 999m, 10m, 5m,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.CheckedIn,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.Valid),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        var sut = CreateSut();

        var result = await sut.SyncActualsAsync(_yearId, actorUserId: null);

        result.Should().Be(1);
        capturedActuals.Should().NotBeNull();
        capturedActuals.Should().HaveCount(1, because: "only the Mar 2–8 week is complete");

        var week = capturedActuals![0];
        week.Monday.Should().Be(new LocalDate(2026, 3, 2));
        week.TicketCount.Should().Be(3);
        week.Revenue.Should().Be(150m);
        week.StripeFees.Should().Be(3.5m);
        week.PlatformFees.Should().Be(1.5m);
    }

    [HumansFact]
    public async Task SyncActualsAsync_BuildsEnglishWeekLabels_RegardlessOfUiCulture()
    {
        // Actuals rows are matched by description, so a non-English operator sync must not
        // produce differently-labelled rows for the same week.
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(Instant.FromUtc(2026, 3, 2, 8, 0), 100m, 2m, 1m, TicketAttendeeStatus.Valid),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        string expected;
        using (new CultureScope("en"))
            expected = $"{new LocalDate(2026, 3, 2).ToWeekdayDayMonth()}–{new LocalDate(2026, 3, 8).ToWeekdayDayMonth()}";

        using (new CultureScope("es"))
            await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().ContainSingle().Which.WeekLabel.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(TicketPaymentStatus.Pending)]
    [InlineData(TicketPaymentStatus.Refunded)]
    [InlineData(TicketPaymentStatus.Cancelled)]
    public async Task SyncActualsAsync_IgnoresNonPaidOrders(TicketPaymentStatus unpaidStatus)
    {
        var purchasedAt = Instant.FromUtc(2026, 3, 3, 10, 0); // inside completed week Mon 2 Mar
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(purchasedAt, 100m, 2m, 1m, TicketAttendeeStatus.Valid),
                BuildOrder(
                    purchasedAt,
                    999m,
                    10m,
                    5m,
                    unpaidStatus,
                    TicketAttendeeStatus.Valid,
                    TicketAttendeeStatus.CheckedIn),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        var sut = CreateSut();

        await sut.SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().NotBeNull().And.ContainSingle();
        capturedActuals![0].TicketCount.Should().Be(1);
        capturedActuals[0].Revenue.Should().Be(100m);
        capturedActuals[0].StripeFees.Should().Be(2m);
        capturedActuals[0].PlatformFees.Should().Be(1m);
    }

    [HumansFact]
    public async Task SyncActualsAsync_TreatsNullFeesAsZero()
    {
        var purchasedAt = Instant.FromUtc(2026, 3, 3, 10, 0); // inside completed week Mon 2 Mar
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(purchasedAt, 100m, stripeFee: null, applicationFee: null, TicketAttendeeStatus.Valid, TicketAttendeeStatus.CheckedIn),
                BuildOrder(purchasedAt, 50m, stripeFee: 1m, applicationFee: 0.2m, TicketAttendeeStatus.Valid),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(2);

        var sut = CreateSut();

        await sut.SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().NotBeNull().And.ContainSingle();
        capturedActuals![0].StripeFees.Should().Be(1m);
        capturedActuals[0].PlatformFees.Should().Be(0.2m);
        capturedActuals[0].Revenue.Should().Be(150m);
    }

    [HumansFact]
    public async Task SyncActualsAsync_StripeFeeTax_IsSummed()
    {
        var purchasedAt = Instant.FromUtc(2026, 3, 3, 10, 0); // inside completed week Mon 2 Mar
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(purchasedAt, 100m, stripeFee: 2m, applicationFee: 1m, TicketAttendeeStatus.Valid)
                    with { FeeTax = 0.42m },
                BuildOrder(purchasedAt, 50m, stripeFee: 1m, applicationFee: 0.5m, TicketAttendeeStatus.Valid),
                BuildOrder(purchasedAt, 50m, stripeFee: 0.7m, applicationFee: 0.5m, TicketAttendeeStatus.Valid)
                    with { FeeTax = 0m },
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        var sut = CreateSut();

        await sut.SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().NotBeNull().And.ContainSingle();
        capturedActuals![0].StripeFees.Should().Be(3.7m);
        capturedActuals[0].StripeFeeTax.Should().Be(0.42m);
        capturedActuals[0].StripeFeesTaxUnknown.Should().Be(1m, because: "null FeeTax means unknown, not zero");
        capturedActuals[0].StripeFeesUntaxed.Should().Be(0.7m);
    }

    [HumansFact]
    public async Task SyncActualsAsync_ProducesEmptyActuals_WhenNoCompletedWeeks()
    {
        // Only orders inside the current week: nothing should be synced.
        var inCurrentWeek = Instant.FromUtc(2026, 3, 10, 12, 0);
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(inCurrentWeek, 75m, 2m, 0.5m, TicketAttendeeStatus.Valid),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(0);

        var sut = CreateSut();

        await sut.SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().NotBeNull().And.BeEmpty();
    }

    [HumansFact]
    public async Task SyncActualsAsync_NoOrders_WritesNothing()
    {
        // Only another event's orders: the year's event has none (moved platform event id / missing state).
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(Instant.FromUtc(2026, 3, 3, 10, 0), 100m, 2m, 1m, TicketAttendeeStatus.Valid)
                    with { IsCurrentEvent = false },
            });

        var result = await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        result.Should().Be(0);
        await _budgetService.DidNotReceiveWithAnyArgs().SyncTicketingActualsAsync(
            default, default!, default);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncActualsAsync_CheckoutEvent_CountsOnlyItsPaidOrders(bool configured)
    {
        var eventId = Guid.NewGuid();
        if (configured)
            _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(
                new BudgetYearDetail(_yearId, "2027", "2027", BudgetYearStatus.Active, false, [], eventId.ToString()));
        var at = Instant.FromUtc(2026, 3, 3, 10, 0);
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                // Last year's mirror stops being current once the active event sells through checkout.
                BuildOrder(at, 999m, 9m, 9m, TicketAttendeeStatus.Valid) with { IsCurrentEvent = false },
                Checkout(BuildOrder(at, 220m, 4m, null, TicketAttendeeStatus.Valid, TicketAttendeeStatus.Void)),
                Checkout(BuildOrder(at, 0m, 4m, null, TicketPaymentStatus.Refunded, TicketAttendeeStatus.Valid)),
                Checkout(BuildOrder(at, 225m, null, null, TicketPaymentStatus.Pending)),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        var week = capturedActuals.Should().ContainSingle().Subject;
        week.Revenue.Should().Be(220m);
        week.TicketCount.Should().Be(1);
        week.StripeFees.Should().Be(4m);

        TicketOrderInfo Checkout(TicketOrderInfo order) => order with
        {
            VendorEventId = eventId.ToString(),
            IsCurrentEvent = true,
            IsCheckout = true,
        };
    }

    [HumansFact]
    public async Task SyncActualsAsync_AllOrdersRefunded_StillSyncsEmptyActuals()
    {
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(Instant.FromUtc(2026, 3, 3, 10, 0), 100m, 2m, 1m,
                    TicketPaymentStatus.Refunded, TicketAttendeeStatus.Valid),
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(0);

        await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().NotBeNull().And.BeEmpty();
    }

    [HumansFact]
    public async Task SyncActualsAsync_NonActiveYear_IsRefused()
    {
        var act = () => CreateSut().SyncActualsAsync(
            Guid.NewGuid(), actorUserId: null);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _budgetService.DidNotReceiveWithAnyArgs().SyncTicketingActualsAsync(
            default, default!, default);
    }

    [HumansFact]
    public async Task SyncActualsAsync_ExcludesOrdersFromOtherEvents()
    {
        var purchasedAt = Instant.FromUtc(2026, 3, 3, 10, 0);
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(purchasedAt, 100m, 2m, 1m, TicketAttendeeStatus.Valid),
                BuildOrder(purchasedAt, 999m, 10m, 5m, TicketAttendeeStatus.Valid) with { IsCurrentEvent = false },
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().ContainSingle().Which.Revenue.Should().Be(100m);
    }

    [HumansFact]
    public async Task SyncActualsAsync_ConfiguredVendorEvent_CountsOnlyThatEventsOrders()
    {
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(
            new BudgetYearDetail(_yearId, "2026", "2026", BudgetYearStatus.Active, false, [], PlatformEventId: "event-2026"));
        var purchasedAt = Instant.FromUtc(2026, 3, 3, 10, 0);
        _ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(new List<TicketOrderInfo>
            {
                BuildOrder(purchasedAt, 100m, 2m, 1m, TicketAttendeeStatus.Valid) with { VendorEventId = "event-2026", IsCurrentEvent = false },
                BuildOrder(purchasedAt, 999m, 10m, 5m, TicketAttendeeStatus.Valid) with { VendorEventId = "event-2025", IsCurrentEvent = true },
            });

        List<TicketingWeeklyActualsInput>? capturedActuals = null;
        _budgetService.SyncTicketingActualsAsync(
                Arg.Any<Guid>(),
                Arg.Do<IReadOnlyList<TicketingWeeklyActualsInput>>(a => capturedActuals = a.ToList()),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(1);

        await CreateSut().SyncActualsAsync(_yearId, actorUserId: null);

        capturedActuals.Should().ContainSingle().Which.Revenue.Should().Be(100m);
    }

    [HumansFact]
    public async Task UpdateProjectionAndRefreshAsync_RequestsOneAtomicUpdate()
    {
        var groupId = Guid.NewGuid();
        var yearId = Guid.NewGuid();
        var actorUserId = Guid.NewGuid();
        var command = new TicketingProjectionUpdateCommand(
            groupId,
            yearId,
            new LocalDate(2026, 3, 1),
            new LocalDate(2026, 6, 1),
            InitialSalesCount: 10,
            DailySalesRate: 2.5m,
            AverageTicketPrice: 95m,
            VatRate: 21,
            StripeFeePercent: 1.4m,
            StripeFeeFixed: 0.25m,
            PlatformFeePercent: 0.5m);
        _budgetService.UpdateTicketingProjectionAsync(groupId, command.StartDate, command.EventDate,
            command.InitialSalesCount, command.DailySalesRate, command.AverageTicketPrice, command.VatRate,
            command.StripeFeePercent, command.StripeFeeFixed, command.PlatformFeePercent, actorUserId,
            refreshProjections: true).Returns(new TicketingProjectionSaveResult(4));

        _budgetService.GetYearByIdAsync(yearId, Arg.Any<CancellationToken>()).Returns(
            new BudgetYearDetail(yearId, "2026", "Budget", BudgetYearStatus.Active, false,
                [new BudgetGroupDetail(groupId, yearId, "Ticketing", 0, false, false, true, null, [])]));
        var sut = CreateSut();

        var result = await sut.UpdateProjectionAsync(command, actorUserId);

        result.Should().Be(new TicketingProjectionSaveResult(4));
        await _budgetService.Received(1).UpdateTicketingProjectionAsync(groupId, command.StartDate, command.EventDate,
            command.InitialSalesCount, command.DailySalesRate, command.AverageTicketPrice, command.VatRate,
            command.StripeFeePercent, command.StripeFeeFixed, command.PlatformFeePercent, actorUserId,
            refreshProjections: true);
    }

    private static TicketOrderInfo BuildOrder(
        Instant purchasedAt,
        decimal totalAmount,
        decimal? stripeFee,
        decimal? applicationFee,
        params TicketAttendeeStatus[] attendeeStatuses)
    {
        return BuildOrder(
            purchasedAt,
            totalAmount,
            stripeFee,
            applicationFee,
            TicketPaymentStatus.Paid,
            attendeeStatuses);
    }

    private static TicketOrderInfo BuildOrder(
        Instant purchasedAt,
        decimal totalAmount,
        decimal? stripeFee,
        decimal? applicationFee,
        TicketPaymentStatus paymentStatus,
        params TicketAttendeeStatus[] attendeeStatuses)
    {
        return new TicketOrderInfo(
            Id: Guid.NewGuid(),
            BuyerEmail: null,
            TotalAmount: totalAmount,
            PaymentStatus: paymentStatus,
            VendorEventId: "event",
            PurchasedAt: purchasedAt,
            MatchedUserId: null,
            IsCurrentEvent: true,
            Attendees: attendeeStatuses.Select(status => new TicketAttendeeInfo(
                Id: Guid.NewGuid(),
                AttendeeName: null,
                AttendeeEmail: null,
                TicketTypeName: null,
                Status: status,
                MatchedUserId: null)).ToList(),
            StripeFee: stripeFee,
            ApplicationFee: applicationFee);
    }
}

public enum SyncBoundary { Year, Sync, Orders, Save }
