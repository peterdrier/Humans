using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Humans.Base.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Humans.Tickets.Services.Stores;
using Humans.Governance.Contracts;
using Humans.Tickets.Models;
using Humans.Tickets.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using Xunit;
using Humans.Tickets.Services.Dtos;
using Humans.Audit.Contracts;
using AwesomeAssertions;
using Humans.Campaigns.Contracts;
using Humans.Users.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain.Checkout;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Services;
using Humans.Base.Constants;
using Humans.Base.Enums;
using NodaTime;
using NSubstitute;
using Humans.Tickets.Domain;
using Humans.Tickets.Contracts;

using Humans.Tickets.Services.Checkout;

namespace Humans.Tickets.Tests.Services;

public sealed class TicketQueryServiceTests : TicketsTestHarness
{
    private FakeCurrentUserContext Caller { get; } = new();

    private readonly TicketRepository _repo;
    private readonly ITicketTransferRepository _transferRepo = Substitute.For<ITicketTransferRepository>();
    private readonly ICampaignService _campaignService = Substitute.For<ICampaignService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IUserEmailService _userEmailService = Substitute.For<IUserEmailService>();
    private readonly ITeamService _teamService = Substitute.For<ITeamService>();
    private readonly ISettingsService _shiftManagementService = Substitute.For<ISettingsService>();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly IEventParticipationRepository _participations = Substitute.For<IEventParticipationRepository>();
    private readonly ITicketCheckoutService _checkout = Substitute.For<ITicketCheckoutService>();
    private readonly TicketQueryService _service;

    public TicketQueryServiceTests()
    {
        _repo = new TicketRepository(TicketsDbFactory, Clock);

        _transferRepo.GetApprovedAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        _service = new TicketQueryService(
            FixedOrgTimeZone.Madrid, _repo,
            _transferRepo,
            _campaignService,
            _userService,
            _userEmailService,
            _teamService,
            Substitute.For<IGovernanceService>(),
            _shiftManagementService,
            _auditLog,
            SystemClock.Instance,
            _participations,
            _checkout, TestTicketsCaller.Create(Caller));

        // Defaults for the Volunteers team lookup — tests that care override them.
        _teamService.GetTeamAsync(SystemTeamIds.Volunteers, Arg.Any<CancellationToken>())
            .Returns(VolunteersTeam([]));

        _participations.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        StubUserInfos(_userService);

        _userEmailService.GetNotificationEmailsByUserIdsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string>());

        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());

        _campaignService.GetCodeTrackingAsync(Arg.Any<CancellationToken>())
            .Returns(new CampaignCodeTrackingData([], []));
    }

    [HumansFact]
    public async Task Dashboard_ArchivedSales_ShowRevenue()
    {
        var repository = Substitute.For<ITicketRepository>();
        repository.GetDashboardTotalsAsync().Returns(new TicketDashboardTotals { TicketsSold = 1, GrossRevenue = 10m });
        repository.GetPaidOrderPaymentMethodsAsync().Returns(Array.Empty<PaidOrderPaymentMethodRow>());
        repository.GetOrderDateAttendeeCountsAsync().Returns(Array.Empty<OrderDateAndCount>());
        repository.GetRecentOrdersAsync(10).Returns(Array.Empty<RecentOrder>());
        var service = new TicketQueryService(FixedOrgTimeZone.Madrid, repository, _transferRepo, _campaignService,
            _userService, _userEmailService, _teamService, Substitute.For<IGovernanceService>(),
            _shiftManagementService, _auditLog, Clock, _participations, _checkout, TestTicketsCaller.Create(Caller));
        var services = new ServiceCollection();
        services.AddKeyedScoped<ITicketManagement>(CachingTicketQueryService.InnerServiceKey, (_, _) => service);
        await using var provider = services.BuildServiceProvider();
        var decorator = new CachingTicketQueryService(provider.GetRequiredService<IServiceScopeFactory>(),
            Clock, NullLogger<CachingTicketQueryService>.Instance);
        var dashboard = new TicketDashboardPageBuilder(decorator);
        var controller = new TicketController(decorator,
            Substitute.For<IUserParticipationBackfillService>(), dashboard, _userService, NullLogger<TicketController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var load = () => controller.Index();

        var result = (await load()).Should().BeOfType<ViewResult>().Subject;
        result.Model.Should().BeOfType<TicketDashboardViewModel>().Which.Stats.Revenue.Should().Be(10m);
    }

    [HumansFact]
    public async Task PostEventHold_AdminChange_IsAudited()
    {
        var actor = Guid.NewGuid();
        await _service.As(Caller, actor).SetPostEventHoldDaysAsync(45);

        (await _service.GetPostEventHoldDaysAsync()).Should().Be(45);
        await _auditLog.Received(1).LogAsync(TicketsAuditActions.TicketPostEventHoldSet, "TicketSettings", Guid.Empty,
            "Set the post-event hold to 45 day(s).", actor);
    }

    [HumansFact]
    public async Task PostEventHold_MissingCaller_LeavesTheSettingAlone()
    {
        Caller.AsNobody();
        var before = await _service.GetPostEventHoldDaysAsync();
        Func<Task> change = () => _service.SetPostEventHoldDaysAsync(45);

        await change.Should().ThrowAsync<AccessDeniedException>();
        (await _service.GetPostEventHoldDaysAsync()).Should().Be(before);
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Holdings_ArchivedHolder_HasNoCurrentDeletionHold()
    {
        var user = Guid.NewGuid();
        SetCurrentEvent("archive");
        SeedOrder("ord_history", "archive", user, (user, TicketAttendeeStatus.Valid));
        await SaveAllAsync();
        _shiftManagementService.GetActiveEventSettings().Returns(new EventSettingsInfo(
            Guid.NewGuid(), "Future event", 2027, "UTC", new LocalDate(2027, 7, 1),
            -10, 5, 9, new Dictionary<int, int>(), null, null));

        var holdings = await _service.GetUserTicketHoldingsAsync(user);

        holdings.Tickets.Should().ContainSingle();
        holdings.PostEventHoldDate.Should().BeNull();
    }

    [HumansTheory]
    [InlineData("matched")]
    [InlineData("emails")]
    public async Task Holdings_Sources_PreserveResults(string boundary)
    {
        var userId = Guid.NewGuid();
        var repository = Substitute.For<ITicketRepository>();
        repository.GetOrdersMatchedToUserAsync(userId, Arg.Any<CancellationToken>()).Returns([]);
        repository.GetAttendeesVisibleToUserAsync(userId, Arg.Any<CancellationToken>()).Returns([]);
        repository.CountValidAttendeesMatchedToUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(boundary is "matched" ? 1 : 0);
        repository.GetValidAttendeeEmailsAsync(Arg.Any<CancellationToken>()).Returns(["fallback@example.org"]);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<UserInfo>());
        var service = new TicketQueryService(FixedOrgTimeZone.Madrid, repository, _transferRepo, _campaignService,
            _userService, _userEmailService, _teamService, Substitute.For<IGovernanceService>(), _shiftManagementService, _auditLog, Clock, _participations, _checkout, TestTicketsCaller.Create(Caller));

        var result = await service.GetUserTicketHoldingsAsync(userId);

        result.TicketCount.Should().Be(boundary is "matched" ? 1 : 0);
        result.PostEventHoldDate.Should().BeNull();
    }

    [HumansTheory]
    [InlineData("Valid", 2026, true)]
    [InlineData("Offered", 2026, true)]
    [InlineData("Void", 2026, false)]
    [InlineData("Valid", 2025, false)]
    public async Task Holdings_HumansIssuedTicket_HoldsDeletion(string state, int year, bool held)
    {
        var userId = Guid.NewGuid();
        var ticketing = new TicketingSettings { Id = Guid.NewGuid(), EventSettingsId = Guid.NewGuid() };
        _checkout.GetTicketsForHolderAsync(userId, Arg.Any<CancellationToken>()).Returns(
        [
            new TicketCheckoutTicket { Id = Guid.NewGuid(), TicketingSettingsId = ticketing.Id, HolderUserId = userId, State = Enum.Parse<TicketCheckoutTicketState>(state) },
        ]);
        _checkout.GetTicketingSettingsAsync(ticketing.Id, Arg.Any<CancellationToken>()).Returns(ticketing);
        _shiftManagementService.GetEventSettingsByIdAsync(ticketing.EventSettingsId, Arg.Any<CancellationToken>())
            .Returns(new EventSettingsInfo(ticketing.EventSettingsId, "Nowhere", year, "Europe/Madrid",
                new LocalDate(year, 7, 1), -10, 5, 9, new Dictionary<int, int>(), null, null));
        var service = new TicketQueryService(FixedOrgTimeZone.Madrid, _repo, _transferRepo, _campaignService,
            _userService, _userEmailService, _teamService, Substitute.For<IGovernanceService>(), _shiftManagementService,
            _auditLog, Clock, _participations, _checkout, TestTicketsCaller.Create(Caller));

        var holdings = await service.GetUserTicketHoldingsAsync(userId);

        // Strike's last day is 10 July; the hold runs to the start of 10 August, Madrid time.
        holdings.PostEventHoldDate.Should().Be(held
            ? new LocalDate(year, 8, 10).AtStartOfDayInZone(DateTimeZoneProviders.Tzdb["Europe/Madrid"]).ToInstant()
            : null);
    }

    [HumansTheory]
    [InlineData("attendees", true)]
    [InlineData("orders", true)]
    [InlineData("donations", true)]
    [InlineData("attendees", false)]
    [InlineData("orders", false)]
    [InlineData("donations", false)]
    public async Task CsvExportReads_Authorized_KeepCompletedAudits(string export, bool hasActor)
    {
        var actor = Guid.NewGuid();
        _userService.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actor }, [], [], null));
        if (hasActor) Caller.AsUser(actor); else Caller.AsNobody();
        var dashboard = new TicketDashboardPageBuilder(_service);
        var controller = new TicketController(_service,
            Substitute.For<IUserParticipationBackfillService>(), dashboard, _userService, NullLogger<TicketController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(hasActor
                        ? [new Claim(ClaimTypes.NameIdentifier, actor.ToString())] : [], "Test"))
                }
            }
        };
        Func<Task<IActionResult>> read = export switch
        {
            "attendees" => controller.ExportAttendees,
            "orders" => controller.ExportOrders,
            _ => controller.ExportDonations
        };

        if (!hasActor)
        {
            await read.Should().ThrowAsync<AccessDeniedException>();
            _auditLog.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            var result = (await read()).Should().BeOfType<FileContentResult>().Which;
            result.FileDownloadName.Should().Be(string.Equals(export, "donations", StringComparison.Ordinal)
                ? "ticketing-donations.csv" : export + "-export.csv");
            result.FileContents.Should().NotBeEmpty();
            _auditLog.ReceivedCalls().Should().ContainSingle();
        }
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_LargePage_DoesNotWrap()
    {
        WireWhoHasntBoughtDependencies(CreateUser("Human", "human@example.com"));
        var first = await _service.GetWhoHasntBoughtAsync(null, null, null, null, 1, 50);
        first.Humans.Should().ContainSingle();
        var result = await _service.GetWhoHasntBoughtAsync(null, null, null, null, int.MaxValue, 50);
        result.Humans.Should().BeEmpty();
        result.TotalCount.Should().Be(1);
    }

    [HumansFact]
    public async Task EraseForUserAsync_Erased_ScrubsTransferData()
    {
        var userId = Guid.NewGuid();

        await _service.EraseForUserAsync(userId, CancellationToken.None);

        await _transferRepo.Received(1).ErasePiiForUserAsync(userId);
    }

    [HumansFact]
    public async Task ContributeForUserAsync_MixedRows_ExportsMatchedOnly()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await TicketsDb.TicketOrders.AddAsync(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "export-order",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.org",
            TotalAmount = 123m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            DiscountCode = "CODE",
            VendorEventId = "event",
            PurchasedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            MatchedUserId = userId
        });
        await TicketsDb.TicketAttendees.AddRangeAsync(
            [
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "matched", TicketOrderId = orderId,
                    AttendeeName = "Holder", AttendeeEmail = "holder@example.org", TicketTypeName = "Full Week",
                    Price = 100m, Status = TicketAttendeeStatus.Valid, VendorEventId = "event",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0), MatchedUserId = userId
                },
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "other", TicketOrderId = orderId,
                    AttendeeName = "Other", AttendeeEmail = "other@example.org", TicketTypeName = "Full Week",
                    Price = 100m, Status = TicketAttendeeStatus.Valid, VendorEventId = "event",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0), MatchedUserId = Guid.NewGuid()
                }
            ]);
        await SaveAllAsync();

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);

        slices.Select(slice => slice.SectionName).Should().BeEquivalentTo(
            TicketQueryService.TicketOrders, TicketQueryService.TicketAttendeeMatches);
        var json = System.Text.Json.JsonSerializer.Serialize(slices);
        json.Should().Contain("buyer@example.org").And.Contain("holder@example.org").And.NotContain("other@example.org");
        var exported = System.Text.Json.JsonSerializer.SerializeToElement(
            slices.ToDictionary(slice => slice.SectionName, slice => slice.Data, StringComparer.Ordinal));
        var order = exported.GetProperty(TicketQueryService.TicketOrders)[0];
        order.GetProperty("PaymentStatus").GetString().Should().Be("Paid");
        order.GetProperty("PurchasedAt").GetString().Should().Be("2026-03-01T10:00:00Z");
        exported.GetProperty(TicketQueryService.TicketAttendeeMatches)[0]
            .GetProperty("Status").GetString().Should().Be("Valid");
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_VoidTickets_AreExcluded()
    {
        var orderId = Guid.NewGuid();
        var order = new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_weekly",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 500m,
            DonationAmount = 25m,
            VatAmount = 28.64m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 5),
            Attendees =
            [
                new TicketAttendee
                {
                    Id = Guid.NewGuid(),
                    VendorTicketId = "tkt_valid_vip",
                    TicketOrderId = orderId,
                    TicketOrder = null!,
                    AttendeeName = "Valid VIP",
                    TicketTypeName = "VIP",
                    Price = 400m,
                    Status = TicketAttendeeStatus.Valid,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 5),
                },
                new TicketAttendee
                {
                    Id = Guid.NewGuid(),
                    VendorTicketId = "tkt_void_vip",
                    TicketOrderId = orderId,
                    TicketOrder = null!,
                    AttendeeName = "Void VIP",
                    TicketTypeName = "VIP",
                    Price = 500m,
                    Status = TicketAttendeeStatus.Void,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 5),
                }
            ]
        };

        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.WeeklySales.Should().ContainSingle();
        result.QuarterlySales.Should().ContainSingle();

        var weekly = result.WeeklySales.Single();
        weekly.WeekStart.Should().Be(new LocalDate(2026, 3, 2));
        weekly.TicketsSold.Should().Be(1);
        weekly.Donations.Should().Be(25m);
        weekly.VipDonations.Should().Be(400m - TicketConstants.VipThresholdEuros);

        var quarterly = result.QuarterlySales.Single();
        quarterly.TicketsSold.Should().Be(1);
        quarterly.Donations.Should().Be(25m);
        quarterly.VipDonations.Should().Be(400m - TicketConstants.VipThresholdEuros);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_RefundedOrCancelled_AreExcluded()
    {
        await TicketsDb.TicketOrders.AddRangeAsync(
            MakeOrder("ord_paid", TicketPaymentStatus.Paid, Instant.FromUtc(2026, 3, 2, 10, 0), 100m, 0m, 9.09m, 1, 0m),
            MakeOrder("ord_refunded", TicketPaymentStatus.Refunded, Instant.FromUtc(2026, 3, 2, 12, 0), 999m, 50m, 90m, 1, 200m),
            MakeOrder("ord_cancelled", TicketPaymentStatus.Cancelled, Instant.FromUtc(2026, 3, 3, 12, 0), 888m, 25m, 80m, 1, 100m));
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.WeeklySales.Should().ContainSingle();
        var weekly = result.WeeklySales.Single();
        weekly.OrderCount.Should().Be(1);
        weekly.GrossRevenue.Should().Be(100m);
        weekly.Donations.Should().Be(0m);
        weekly.VatAmount.Should().Be(9.09m);
        weekly.TicketsSold.Should().Be(1);
        weekly.VipDonations.Should().Be(0m);
        weekly.NetTicketRevenue.Should().Be(90.91m);
        result.QuarterlySales.Single().NetTicketRevenue.Should().Be(90.91m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_MonthlySales_SplitPerMonth()
    {
        // 400 seat + 25 standalone donation = 425 gross; VAT base is min(400, 315) = 315.
        var march = MakeOrder("ord_mar", TicketPaymentStatus.Paid, Instant.FromUtc(2026, 3, 2, 10, 0), 425m, 25m, 28.64m, 1, 85m);
        march.StripeFee = 5.50m;
        march.ApplicationFee = 2m;
        march.FeeTax = 1.16m;
        march.WithheldTax = 0.30m;
        var april = MakeOrder("ord_apr", TicketPaymentStatus.Paid, Instant.FromUtc(2026, 4, 20, 10, 0), 315m, 0m, 28.64m, 1, 0m);
        april.StripeFee = 3m;
        april.ApplicationFee = 1m;
        var marchRefund = MakeOrder("ord_mar_refund", TicketPaymentStatus.Refunded, Instant.FromUtc(2026, 3, 9, 10, 0), 200m, 0m, 0m, 1, 0m);
        marchRefund.StripeFee = 4m;
        marchRefund.ApplicationFee = 1.50m;
        marchRefund.FeeTax = 0.84m;
        var mayRefund = MakeOrder("ord_may_refund", TicketPaymentStatus.Refunded, Instant.FromUtc(2026, 5, 1, 10, 0), 315m, 0m, 0m, 1, 0m);
        mayRefund.StripeFee = 6m;
        mayRefund.ApplicationFee = 2.50m;
        await TicketsDb.TicketOrders.AddRangeAsync(
            march,
            april,
            marchRefund,
            mayRefund,
            MakeOrder("ord_cancelled", TicketPaymentStatus.Cancelled, Instant.FromUtc(2026, 3, 3, 12, 0), 888m, 0m, 0m, 1, 0m));
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.MonthlySales.Select(m => m.MonthLabel).Should().BeEquivalentTo(new[] { "2026-03", "2026-04", "2026-05" });

        var mar = result.MonthlySales.Single(month => string.Equals(month.MonthLabel, "2026-03", StringComparison.Ordinal));
        mar.OrderCount.Should().Be(1);
        mar.TicketsSold.Should().Be(1);
        mar.GrossRevenue.Should().Be(425m);
        mar.Donations.Should().Be(25m);
        mar.VipDonations.Should().Be(85m);
        mar.VatAmount.Should().Be(28.64m);
        mar.TicketIncomeInclVat.Should().Be(315m);
        mar.TicketIncomeExVat.Should().Be(315m - 28.64m);
        // Refunds return the gross, not the fees already charged.
        mar.StripeFees.Should().Be(5.50m + 4m);
        mar.ApplicationFees.Should().Be(2m + 1.50m);
        mar.FeeTax.Should().Be(1.16m + 0.84m);
        mar.WithheldTax.Should().Be(0.30m);
        mar.RefundedGross.Should().Be(200m);

        var apr = result.MonthlySales.Single(month => string.Equals(month.MonthLabel, "2026-04", StringComparison.Ordinal));
        apr.GrossRevenue.Should().Be(315m);
        apr.TicketIncomeInclVat.Should().Be(315m);
        apr.TicketIncomeExVat.Should().Be(315m - 28.64m);
        apr.StripeFees.Should().Be(3m);
        apr.RefundedGross.Should().Be(0m);

        var may = result.MonthlySales.Single(month => string.Equals(month.MonthLabel, "2026-05", StringComparison.Ordinal));
        may.OrderCount.Should().Be(0);
        may.GrossRevenue.Should().Be(0m);
        may.TicketIncomeInclVat.Should().Be(0m);
        may.RefundedGross.Should().Be(315m);
        may.StripeFees.Should().Be(6m);
        may.ApplicationFees.Should().Be(2.50m);

        var total = MonthlySalesAggregate.Total(result.MonthlySales);
        total.OrderCount.Should().Be(2);
        total.TicketsSold.Should().Be(2);
        total.GrossRevenue.Should().Be(740m);
        total.Donations.Should().Be(25m);
        total.VipDonations.Should().Be(85m);
        total.VatAmount.Should().Be(57.28m);
        total.TicketIncomeInclVat.Should().Be(630m);
        total.TicketIncomeExVat.Should().Be(572.72m);
        total.StripeFees.Should().Be(18.50m);
        total.ApplicationFees.Should().Be(7m);
        total.FeeTax.Should().Be(2m);
        total.WithheldTax.Should().Be(0.30m);
        total.RefundedGross.Should().Be(515m);
    }

    [HumansFact]
    public async Task GetDashboardStatsAsync_NetRevenue_DeductsFeeVat()
    {
        var order = MakeOrder("ord_fees", TicketPaymentStatus.Paid, Instant.FromUtc(2026, 3, 2, 10, 0), 315m, 0m, 28.64m, 1, 0m);
        order.StripeFee = 5m;
        order.ApplicationFee = 2m;
        order.FeeTax = 1.05m;
        order.WithheldTax = 0.50m;
        await TicketsDb.TicketOrders.AddAsync(order);
        await SaveAllAsync();

        var stats = await _service.GetDashboardStatsAsync();

        stats.TotalFeeTax.Should().Be(1.05m);
        stats.TotalWithheldTax.Should().Be(0.50m);
        stats.NetRevenue.Should().Be(315m - 5m - 2m - 1.05m - 0.50m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_MonthlySales_UseMadridMonth()
    {
        // 23:30 UTC on 31 Dec is 00:30 on 1 Jan in Europe/Madrid (UTC+1) — January's books.
        TicketsDb.TicketOrders.Add(
            MakeOrder("ord_ny", TicketPaymentStatus.Paid, Instant.FromUtc(2025, 12, 31, 23, 30), 315m, 0m, 28.64m, 1, 0m));
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.MonthlySales.Select(m => m.MonthLabel).Should().Equal("2026-01");
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_MonthlyIncome_ExcludesVoidSeats()
    {
        var orderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_void_seat",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 200m,
            DonationAmount = 0m,
            VatAmount = 9.09m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            Attendees =
            [
                MakePricedAttendee(orderId, "tkt_live", "Full Week", 100m, TicketAttendeeStatus.Valid),
                MakePricedAttendee(orderId, "tkt_void", "Full Week", 100m, TicketAttendeeStatus.Void)
            ]
        });
        await SaveAllAsync();

        var month = (await _service.GetSalesAggregatesAsync()).MonthlySales.Single();

        month.GrossRevenue.Should().Be(200m);
        month.TicketsSold.Should().Be(1);
        // The VAT was charged on the one live seat; ticket income must be that same base.
        month.TicketIncomeInclVat.Should().Be(100m);
        month.TicketIncomeExVat.Should().Be(100m - 9.09m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_TransferredSeat_CountsOnce()
    {
        // An automated transfer voids the original seat and adds a Valid replacement at the
        // same price on the same order; TotalAmount never moves. The month must report one seat.
        var orderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_transferred",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 315m,
            DonationAmount = 0m,
            VatAmount = 28.64m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            Attendees =
            [
                MakePricedAttendee(orderId, "tkt_original", "Full Week", 315m, TicketAttendeeStatus.Void),
                MakePricedAttendee(orderId, "tkt_reissued", "Full Week", 315m, TicketAttendeeStatus.Valid)
            ]
        });
        await SaveAllAsync();

        var month = (await _service.GetSalesAggregatesAsync()).MonthlySales.Single();

        month.TicketsSold.Should().Be(1);
        month.TicketIncomeInclVat.Should().Be(315m);
        month.TicketIncomeExVat.Should().Be(315m - 28.64m);
        month.TicketIncomeExVat.Should().BeGreaterThanOrEqualTo(0m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_Tickets_GroupByTypePrice()
    {
        var orderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_by_type",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 700m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            Attendees =
            [
                MakePricedAttendee(orderId, "tkt_fw_1", "Full Week", 100m, TicketAttendeeStatus.Valid),
                MakePricedAttendee(orderId, "tkt_fw_2", "Full Week", 100m, TicketAttendeeStatus.CheckedIn),
                MakePricedAttendee(orderId, "tkt_fw_early", "Full Week", 80m, TicketAttendeeStatus.Valid),
                MakePricedAttendee(orderId, "tkt_vip", "VIP", 420m, TicketAttendeeStatus.Valid)
            ]
        });
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.ByTicketType.Should().HaveCount(3);

        var vip = result.ByTicketType.Single(t => string.Equals(t.TicketTypeName, "VIP", StringComparison.Ordinal));
        vip.TicketTypeName.Should().Be("VIP");
        vip.Price.Should().Be(420m);
        vip.TicketsSold.Should().Be(1);
        vip.FaceValue.Should().Be(420m);

        var fullWeek = result.ByTicketType.Single(t => string.Equals(t.TicketTypeName, "Full Week", StringComparison.Ordinal) && t.Price == 100m);
        fullWeek.TicketTypeName.Should().Be("Full Week");
        fullWeek.Price.Should().Be(100m);
        fullWeek.TicketsSold.Should().Be(2);
        fullWeek.FaceValue.Should().Be(200m);

        var earlyBird = result.ByTicketType.Single(t => string.Equals(t.TicketTypeName, "Full Week", StringComparison.Ordinal) && t.Price == 80m);
        earlyBird.TicketTypeName.Should().Be("Full Week");
        earlyBird.Price.Should().Be(80m);
        earlyBird.TicketsSold.Should().Be(1);
        earlyBird.FaceValue.Should().Be(80m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_TicketTypes_ExcludeUnpaidOrders()
    {
        var paidOrderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = paidOrderId,
            VendorOrderId = "ord_paid",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 200m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            Attendees =
            [
                MakePricedAttendee(paidOrderId, "tkt_valid", "Full Week", 100m, TicketAttendeeStatus.Valid),
                MakePricedAttendee(paidOrderId, "tkt_void", "Full Week", 100m, TicketAttendeeStatus.Void)
            ]
        });

        var refundedOrderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = refundedOrderId,
            VendorOrderId = "ord_refunded",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 400m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Refunded,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 12, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 12, 0),
            Attendees =
            [
                MakePricedAttendee(refundedOrderId, "tkt_refunded", "VIP", 400m, TicketAttendeeStatus.Valid)
            ]
        });

        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        var row = result.ByTicketType.Should().ContainSingle().Subject;
        row.TicketTypeName.Should().Be("Full Week");
        row.Price.Should().Be(100m);
        row.TicketsSold.Should().Be(1);
        row.FaceValue.Should().Be(100m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_ByTicketType_IsEmptyWithoutData()
    {
        var result = await _service.GetSalesAggregatesAsync();

        result.ByTicketType.Should().BeEmpty();
        result.ByDiscountCampaign.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("  vol1\t", 1)]
    [InlineData(" \tRecipient\n", 2)]
    public async Task CodeTrackingSearch_IgnoresSurroundingWhitespace(string search, int expectedRows)
    {
        var campaignId = Guid.NewGuid();
        var createdAt = Instant.FromUtc(2026, 1, 1, 0, 0);
        StubCodeTracking(new CampaignCodeTrackingSummary(campaignId, "Volunteer Comps", TotalGrants: 2, Redeemed: 0) { CreatedAt = createdAt },
            [("VOL1", campaignId), ("VOL2", campaignId)]);

        var result = await _service.GetCodeTrackingDataAsync(search);

        result.Codes.Should().HaveCount(expectedRows);
        result.Codes.Should().Contain(row => string.Equals(row.Code, "VOL1", StringComparison.Ordinal));
        result.TotalCodesSent.Should().Be(2);
        result.Campaigns.Should().ContainSingle();
        result.Campaigns[0].CreatedAt.Should().Be(createdAt);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_Campaigns_SplitGrantedCodes()
    {
        var campaignId = Guid.NewGuid();
        var createdAt = Instant.FromUtc(2026, 1, 1, 0, 0);
        StubCodeTracking(
            new CampaignCodeTrackingSummary(campaignId, "Volunteer Comps", TotalGrants: 3, Redeemed: 2) { CreatedAt = createdAt },
            [("VOL1", campaignId), ("VOL2", campaignId), ("VOL3", campaignId)]);

        await TicketsDb.TicketOrders.AddRangeAsync(
            MakeDiscountOrder("ord_vol1", TicketPaymentStatus.Paid, "VOL1", 50m),
            MakeDiscountOrder("ord_vol2", TicketPaymentStatus.Paid, "VOL2", 30m),
            MakeDiscountOrder("ord_promo", TicketPaymentStatus.Paid, "PROMO10", 10m),
            MakeDiscountOrder("ord_refunded", TicketPaymentStatus.Refunded, "VOL3", 999m));
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        result.ByDiscountCampaign.Should().HaveCount(2);

        var campaign = result.ByDiscountCampaign.Single(c => c.CodesGranted is not null);
        campaign.CampaignTitle.Should().Be("Volunteer Comps");
        campaign.CreatedAt.Should().Be(createdAt);
        campaign.CodesGranted.Should().Be(3);
        campaign.CodesUsed.Should().Be(2);
        campaign.AverageDiscount.Should().Be(40m);
        campaign.TotalDiscount.Should().Be(80m);

        var vendor = result.ByDiscountCampaign.Single(c => c.CodesGranted is null);
        vendor.CampaignTitle.Should().Be("No campaign (vendor codes)");
        vendor.CodesGranted.Should().BeNull();
        vendor.CodesUsed.Should().Be(1);
        vendor.AverageDiscount.Should().Be(10m);
        vendor.TotalDiscount.Should().Be(10m);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_CampaignNoRedemptions_IsKept()
    {
        var campaignId = Guid.NewGuid();
        StubCodeTracking(
            new CampaignCodeTrackingSummary(campaignId, "Unused Comps", TotalGrants: 4, Redeemed: 0),
            [("UNUSED1", campaignId), ("UNUSED2", campaignId)]);

        await TicketsDb.TicketOrders.AddAsync(
            MakeDiscountOrder("ord_unpaid", TicketPaymentStatus.Refunded, "UNUSED1", 25m));
        await SaveAllAsync();

        var result = await _service.GetSalesAggregatesAsync();

        var row = result.ByDiscountCampaign.Should().ContainSingle().Subject;
        row.CampaignTitle.Should().Be("Unused Comps");
        row.CodesGranted.Should().Be(4);
        row.CodesUsed.Should().Be(0);
        row.AverageDiscount.Should().Be(0m);
        row.TotalDiscount.Should().Be(0m);
    }

    private void StubCodeTracking(
        CampaignCodeTrackingSummary summary,
        IEnumerable<(string Code, Guid CampaignId)> grants)
    {
        var grantRows = grants
            .Select(g => new CampaignCodeTrackingGrant(
                g.CampaignId, summary.CampaignTitle, Guid.NewGuid(),
                "Recipient", g.Code, RedeemedAt: null))
            .ToList();

        _campaignService.GetCodeTrackingAsync(Arg.Any<CancellationToken>())
            .Returns(new CampaignCodeTrackingData([summary], grantRows));
    }

    private static TicketOrder MakeDiscountOrder(
        string vendorOrderId,
        TicketPaymentStatus paymentStatus,
        string discountCode,
        decimal discountAmount) =>
        new()
        {
            Id = Guid.NewGuid(),
            VendorOrderId = vendorOrderId,
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 100m,
            Currency = "EUR",
            PaymentStatus = paymentStatus,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
            DiscountCode = discountCode,
            DiscountAmount = discountAmount,
        };

    [HumansFact]
    public async Task GetAvailableTicketTypesAsync_ReturnsDistinctTypes()
    {
        var orderId = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_ticket_type_options",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 300m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            Attendees =
            [
                MakeAttendee(orderId, "tkt_weekend", "Weekend"),
                MakeAttendee(orderId, "tkt_vip", "VIP"),
                MakeAttendee(orderId, "tkt_full_week", "Full Week"),
                MakeAttendee(orderId, "tkt_weekend_duplicate", "Weekend")
            ]
        });
        await SaveAllAsync();

        var types = await _service.GetAvailableTicketTypesAsync();

        types.Should().BeEquivalentTo("Full Week", "VIP", "Weekend");
    }

    [HumansFact]
    public async Task GetOrdersPageAsync_ReturnsPagedResults()
    {
        var buyer = CreateUser("Buyer Human", "buyer-human@example.com");
        buyer.BurnerName = "Buyer Human";
        Db.Users.Add(buyer);
        for (var i = 0; i < 5; i++)
        {
            var order = MakeOrder(
                $"ord_{i}", TicketPaymentStatus.Paid,
                Instant.FromUtc(2026, 3, 1 + i, 10, 0),
                100m, 0m, 9.09m, 1, 0m);
            if (i == 4) order.MatchedUserId = buyer.Id;
            TicketsDb.TicketOrders.Add(order);
        }

        await SaveAllAsync();

        var result = await _service.GetOrdersPageAsync(
            null, "date", true, 1, 2, null, null, null);

        result.TotalCount.Should().Be(5);
        result.Rows.Should().HaveCount(2);
        result.Rows[0].VendorOrderId.Should().Be("ord_4");
        result.Rows[0].MatchedUserId.Should().Be(buyer.Id);
        result.Rows[0].TotalAmount.Should().Be(100m);
        result.Rows[0].VatAmount.Should().Be(9.09m);
        result.Rows[1].MatchedUserId.Should().BeNull();
        await _userService.DidNotReceive().GetUserInfosAsync(
            Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansFact(Timeout = 10000)]
    public async Task GetOrdersPageAsync_FiltersbyPaymentStatus()
    {
        TicketsDb.TicketOrders.Add(MakeOrder("ord_paid", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 100m, 0m, 9.09m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_refund", TicketPaymentStatus.Refunded,
            Instant.FromUtc(2026, 3, 2, 10, 0), 200m, 0m, 0m, 1, 0m));
        await SaveAllAsync();

        var result = await _service.GetOrdersPageAsync(
            null, "date", true, 1, 25, "Paid", null, null);

        result.TotalCount.Should().Be(1);
        result.Rows.Single().VendorOrderId.Should().Be("ord_paid");
    }

    [HumansFact]
    public async Task GetOrdersPageAsync_SortsByAmount()
    {
        TicketsDb.TicketOrders.Add(MakeOrder("ord_cheap", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 50m, 0m, 0m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_expensive", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 2, 10, 0), 500m, 0m, 0m, 1, 0m));
        await SaveAllAsync();

        var result = await _service.GetOrdersPageAsync(
            null, "amount", false, 1, 25, null, null, null);

        result.Rows.First().VendorOrderId.Should().Be("ord_cheap");
        result.Rows.Last().VendorOrderId.Should().Be("ord_expensive");
    }

    [HumansFact]
    public async Task GetOrdersPageAsync_SortTies_BreakById()
    {
        // Equal amounts, inserted in reverse Id order: only the Id tie-breaker yields Id order.
        var ids = new[] { new Guid("00000000-0000-0000-0000-000000000003"),
            new Guid("00000000-0000-0000-0000-000000000002"), new Guid("00000000-0000-0000-0000-000000000001") };
        foreach (var id in ids)
        {
            var order = MakeOrder($"ord_{id}", TicketPaymentStatus.Paid,
                Instant.FromUtc(2026, 3, 1, 10, 0), 100m, 0m, 0m, 1, 0m, id);
            TicketsDb.TicketOrders.Add(order);
        }
        await SaveAllAsync();

        var paged = new List<string>();
        for (var page = 1; page <= ids.Length; page++)
        {
            var result = await _service.GetOrdersPageAsync(
                null, "amount", false, page, 1, null, null, null);
            paged.Add(result.Rows.Single().VendorOrderId);
        }

        paged.Should().Equal(ids.Order().Select(id => $"ord_{id}"));
    }

    [HumansFact]
    public async Task GetAttendeesPageAsync_SortTies_BreakById()
    {
        // Equal prices, inserted in reverse Id order: only the Id tie-breaker yields Id order.
        var order = MakeOrder("ord_ties", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 300m, 0m, 0m, 3, 0m,
            attendeeId: i => new Guid($"00000000-0000-0000-0000-00000000000{4 - i}"));
        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var paged = new List<string>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await _service.GetAttendeesPageAsync(
                null, "price", false, page, 1, null, null, null, null);
            paged.Add(result.Rows.Single().AttendeeName);
        }

        paged.Should().Equal(order.Attendees.OrderBy(a => a.Id).Select(a => a.AttendeeName));
    }

    [HumansFact]
    public async Task GetAttendeesPageAsync_ReturnsPagedResults()
    {
        var human = CreateUser("Attendee Human", "attendee-human@example.com");
        human.BurnerName = "Attendee Human";
        Db.Users.Add(human);
        var order = MakeOrder("ord_1", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 300m, 0m, 0m, 3, 0m);
        foreach (var attendee in order.Attendees) attendee.MatchedUserId = human.Id;
        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var result = await _service.GetAttendeesPageAsync(
            null, "name", false, 1, 2, null, null, null, null);

        result.TotalCount.Should().Be(3);
        result.Rows.Should().HaveCount(2);
        result.Rows.Should().OnlyContain(row => row.MatchedUserId == human.Id
            && string.Equals(row.TicketTypeName, "Full Week", StringComparison.Ordinal) && row.Price == TicketConstants.VipThresholdEuros);
        await _userService.DidNotReceive().GetUserInfosAsync(
            Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetAttendeesPageAsync_FiltersByTicketType()
    {
        var orderId = Guid.NewGuid();
        var order = new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_types",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 300m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            Attendees =
            [
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "tkt_fw",
                    TicketOrderId = orderId, TicketOrder = null!,
                    AttendeeName = "A1", TicketTypeName = "Full Week",
                    Price = 100m, Status = TicketAttendeeStatus.Valid,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0)
                },
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "tkt_vip",
                    TicketOrderId = orderId, TicketOrder = null!,
                    AttendeeName = "A2", TicketTypeName = "VIP",
                    Price = 400m, Status = TicketAttendeeStatus.Valid,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0)
                }
            ]
        };
        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var result = await _service.GetAttendeesPageAsync(
            null, "name", false, 1, 25, "VIP", null, null, null);

        result.TotalCount.Should().Be(1);
        result.Rows.Single().TicketTypeName.Should().Be("VIP");
    }

    [HumansFact]
    public async Task GetAttendeesPageAsync_FiltersByOrderId()
    {
        TicketsDb.TicketOrders.Add(MakeOrder("ord_A", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 100m, 0m, 0m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_B", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 2, 10, 0), 200m, 0m, 0m, 2, 0m));
        await SaveAllAsync();

        var result = await _service.GetAttendeesPageAsync(
            null, "name", false, 1, 25, null, null, null, "ord_A");

        result.TotalCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_ReturnsActiveHumansWithTicketStatus()
    {
        var userWithTicket = CreateUser("Has Ticket", "hasticket@example.com");
        var userWithout = CreateUser("No Ticket", "noticket@example.com");

        SetCurrentEvent("ev_test");
        SeedOrder("ord_1", "ev_test", buyerId: userWithTicket.Id, (userWithTicket.Id, TicketAttendeeStatus.Valid));
        await SaveAllAsync();

        // Wire service dependencies — both users are Volunteers members with Profiles.
        WireWhoHasntBoughtDependencies(userWithTicket, userWithout);
        SeedCheckoutSale(active: true, holderId: userWithTicket.Id);

        var result = await _service.GetWhoHasntBoughtAsync(null, null, null, null, 1, 25);

        result.TotalCount.Should().Be(2);
        result.Humans.Should().Contain(h => h.UserId == userWithTicket.Id && h.HasTicket);
        result.Humans.Should().Contain(h => h.UserId == userWithout.Id && !h.HasTicket);
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_FiltersByTicketStatus()
    {
        var userWithTicket = CreateUser("Has Ticket", "has@example.com");
        var userWithout = CreateUser("No Ticket", "no@example.com");

        SetCurrentEvent("ev_test");
        SeedOrder("ord_1", "ev_test", buyerId: userWithTicket.Id, (userWithTicket.Id, TicketAttendeeStatus.CheckedIn));
        await SaveAllAsync();

        WireWhoHasntBoughtDependencies(userWithTicket, userWithout);
        SeedCheckoutSale(active: true, holderId: userWithTicket.Id);

        var notBought = await _service.GetWhoHasntBoughtAsync(null, null, null, "not_bought", 1, 25);
        notBought.TotalCount.Should().Be(1);
        notBought.Humans.Single().UserId.Should().Be(userWithout.Id);

        var bought = await _service.GetWhoHasntBoughtAsync(null, null, null, "bought", 1, 25);
        bought.TotalCount.Should().Be(1);
        bought.Humans.Single().UserId.Should().Be(userWithTicket.Id);
    }

    [HumansFact]
    public async Task GetWhoHasntBought_RetiredVendor_ReturnsNoCurrentHolder()
    {
        var holder = CreateUser("Historical holder", "historic@example.com");
        SetCurrentEvent("ev_test");
        SeedOrder("old", "ev_test", null, (holder.Id, TicketAttendeeStatus.CheckedIn));
        await SaveAllAsync();
        WireWhoHasntBoughtDependencies(holder);

        var result = await _service.GetWhoHasntBoughtAsync(null, null, null, null, 1, 25);

        result.Humans.Should().ContainSingle().Which.HasTicket.Should().BeFalse();
        (await _service.GetVendorTicketOrdersAsync()).Should().ContainSingle().Which.IsCurrentEvent.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_OtherEventTickets_DoNotCount()
    {
        var buyerOnly = CreateUser("Buyer Only", "buyer@example.com");
        var voided = CreateUser("Voided", "voided@example.com");
        var lastYear = CreateUser("Last Year", "lastyear@example.com");

        SetCurrentEvent("ev_test");
        SeedOrder("ord_buyer", "ev_test", buyerId: buyerOnly.Id, (null, TicketAttendeeStatus.Valid));
        SeedOrder("ord_void", "ev_test", buyerId: null, (voided.Id, TicketAttendeeStatus.Void));
        SeedOrder("ord_old", "ev_old", buyerId: null, (lastYear.Id, TicketAttendeeStatus.Valid));
        await SaveAllAsync();

        WireWhoHasntBoughtDependencies(buyerOnly, voided, lastYear);

        var result = await _service.GetWhoHasntBoughtAsync(null, null, null, null, 1, 25);

        result.TotalCount.Should().Be(3);
        result.Humans.Should().OnlyContain(h => !h.HasTicket);
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_MatchesBySecondaryVerifiedEmail()
    {
        var target = CreateUser("Target", "primary@example.com");
        target.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = target.Id,
            Email = "secondary@alt.example",
            IsVerified = true,
            IsPrimary = false,
        });
        var other = CreateUser("Other", "other@example.com");

        WireWhoHasntBoughtDependencies(target, other);

        var result = await _service.GetWhoHasntBoughtAsync("alt.example", null, null, null, 1, 25);

        result.TotalCount.Should().Be(1);
        result.Humans.Single().UserId.Should().Be(target.Id);
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_IgnoresUnverifiedEmailWhenMatching()
    {
        var target = CreateUser("Target", "primary@example.com");
        target.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = target.Id,
            Email = "unverified@alt.example",
            IsVerified = false,
            IsPrimary = false,
        });

        WireWhoHasntBoughtDependencies(target);

        var result = await _service.GetWhoHasntBoughtAsync("alt.example", null, null, null, 1, 25);

        result.TotalCount.Should().Be(0);
    }

    [HumansFact]
    public async Task GetAttendeeExportDataAsync_ReturnsAllAttendees()
    {
        var actor = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var order = new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_export",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 200m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            Attendees =
            [
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "tkt_z",
                    TicketOrderId = orderId, TicketOrder = null!,
                    AttendeeName = "Zara", TicketTypeName = "Full Week",
                    Price = 100m, Status = TicketAttendeeStatus.Valid,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0)
                },
                new TicketAttendee
                {
                    Id = Guid.NewGuid(), VendorTicketId = "tkt_a",
                    TicketOrderId = orderId, TicketOrder = null!,
                    AttendeeName = "Alice", TicketTypeName = "VIP",
                    Price = 400m, Status = TicketAttendeeStatus.Valid,
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0)
                }
            ]
        };

        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var rows = await _service.As(Caller, actor).GetAttendeeExportDataAsync();

        rows.Select(r => r.AttendeeName).Should().BeEquivalentTo("Alice", "Zara");
        rows.Should().OnlyContain(r => string.Equals(r.VendorOrderId, "ord_export", StringComparison.Ordinal));
        await _auditLog.Received(1).LogAsync(TicketsAuditActions.TicketAttendeesExported, "Tickets", Guid.Empty,
            "Attendee list exported: 2 rows", actor);
    }

    [HumansFact]
    public async Task GetOrderExportDataAsync_ReturnsAllOrdersWithDetails()
    {
        var actor = Guid.NewGuid();
        TicketsDb.TicketOrders.Add(MakeOrder("ord_old", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 1, 1, 10, 0), 100m, 5m, 9.09m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_new", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 200m, 10m, 18.18m, 2, 0m));
        await SaveAllAsync();

        var rows = await _service.As(Caller, actor).GetOrderExportDataAsync();

        rows.Should().HaveCount(2);
        rows.Single(r => string.Equals(r.Date, "2026-03-01", StringComparison.Ordinal)).AttendeeCount.Should().Be(2);
        rows.Single(r => string.Equals(r.Date, "2026-01-01", StringComparison.Ordinal)).AttendeeCount.Should().Be(1);
        await _auditLog.Received(1).LogAsync(TicketsAuditActions.TicketOrdersExported, "Tickets", Guid.Empty,
            "Order list exported: 2 rows", actor);
    }

    [HumansFact]
    public async Task GetOrderExportDataAsync_LiveSeats_CarryVipDonation()
    {
        // Two live VIP seats at 400 (85 above the 315 threshold each); a voided 1000 seat must not count.
        var order = MakeOrder("ord_vip", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 900m, 100m, 57.27m, 2, 85m);
        order.Attendees.Add(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "ord_vip_void",
            TicketOrderId = order.Id,
            TicketOrder = null!,
            AttendeeName = "Voided",
            TicketTypeName = "VIP",
            Price = 1000m,
            Status = TicketAttendeeStatus.Void,
            VendorEventId = "ev_test",
            SyncedAt = order.PurchasedAt,
        });
        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var row = (await _service.As(Caller, Guid.NewGuid()).GetOrderExportDataAsync()).Single();

        row.VendorOrderId.Should().Be("ord_vip");
        row.DonationAmount.Should().Be(100m);
        row.VipDonations.Should().Be(170m);
    }

    [HumansFact]
    public async Task GetDonationExportDataAsync_PaidDonors_CarryPurchaseInstants()
    {
        TicketsDb.TicketOrders.Add(MakeOrder("ord_plain", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 1, 10, 0), 315m, 0m, 28.64m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_vip", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 4, 1, 10, 0), 400m, 0m, 28.64m, 1, 85m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_gift", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 15, 10, 0), 365m, 50m, 28.64m, 1, 0m));
        TicketsDb.TicketOrders.Add(MakeOrder("ord_refunded", TicketPaymentStatus.Refunded,
            Instant.FromUtc(2026, 3, 20, 10, 0), 400m, 0m, 28.64m, 1, 85m));
        // Both kinds on one order; bought 23:30 UTC on 31 Mar = 01:30 on 1 Apr in Europe/Madrid.
        TicketsDb.TicketOrders.Add(MakeOrder("ord_both", TicketPaymentStatus.Paid,
            Instant.FromUtc(2026, 3, 31, 23, 30), 450m, 50m, 28.64m, 1, 85m));
        await SaveAllAsync();
        var actor = Guid.NewGuid();

        var rows = await _service.As(Caller, actor).GetDonationExportDataAsync();

        rows.OrderBy(r => r.PurchasedAt).Select(r => (r.VendorOrderId, r.Type, r.Amount)).Should().Equal(
            ("ord_gift", DonationExportRow.SeparateDonation, 50m),
            ("ord_both", DonationExportRow.VipTicket, 85m),
            ("ord_both", DonationExportRow.SeparateDonation, 50m),
            ("ord_vip", DonationExportRow.VipTicket, 85m));
        rows.Where(r => string.Equals(r.VendorOrderId, "ord_both", StringComparison.Ordinal))
            .Should().AllSatisfy(r =>
            {
                r.Date.Should().Be("2026-04-01");
                r.PurchasedAt.Should().Be(Instant.FromUtc(2026, 3, 31, 23, 30));
            });
        rows.Should().AllSatisfy(r => r.BuyerEmail.Should().Be("buyer@example.com"));
        await _auditLog.Received(1).LogAsync(
            TicketsAuditActions.TicketDonationsExported, "Tickets", Guid.Empty,
            Arg.Is<string>(d => d.Contains("4 donation rows", StringComparison.Ordinal) && d.Contains("270.00", StringComparison.Ordinal)),
            actor);
    }

    [HumansFact]
    public async Task GetDonationExportDataAsync_PaidHumansOrders_AreIncluded()
    {
        var ticketing = new TicketingSettings { Id = Guid.NewGuid() };
        TicketCheckoutOrder Order(TicketCheckoutOrderState state, Instant paidAt, params (long Minor, string? Purpose)[] gifts) => new()
        {
            Id = Guid.NewGuid(),
            TicketingSettingsId = ticketing.Id,
            BuyerName = "Ana Buyer",
            BuyerEmail = "ana@example.com",
            State = state,
            PaidAt = paidAt,
            Lines =
            [
                new TicketCheckoutOrderLine { Kind = OrderLineKind.Ticket, AmountMinor = 22500, HolderName = "Ana Buyer" },
                .. gifts.Select(g => new TicketCheckoutOrderLine
                    { Kind = OrderLineKind.Donation, AmountMinor = g.Minor, DonationPurpose = g.Purpose }),
            ],
        };
        var paid = Order(TicketCheckoutOrderState.Paid, Instant.FromUtc(2027, 1, 2, 9, 0),
            (17500, null), (2000, "Low income pool"));
        var unpaid = Order(TicketCheckoutOrderState.Pending, Instant.FromUtc(2027, 1, 2, 9, 0), (5000, null));
        _checkout.ListTicketingSettingsAsync(Arg.Any<CancellationToken>()).Returns([ticketing]);
        _checkout.GetOrdersForSettingsAsync(ticketing.Id, Arg.Any<CancellationToken>()).Returns([paid, unpaid]);

        var rows = await _service.As(Caller, Guid.NewGuid()).GetDonationExportDataAsync();

        rows.Select(r => (r.Date, r.VendorOrderId, r.Type, r.Amount)).Should().Equal(
            ("2027-01-02", paid.Reference, "Donation: General", 175m),
            ("2027-01-02", paid.Reference, "Donation: Low income pool", 20m));
        rows[0].BuyerName.Should().Be("Ana Buyer");
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_ActiveEventInHumans_ReplacesVendorCurrent()
    {
        SetCurrentEvent("ev_test");
        SeedOrder("ord_2026", "ev_test", buyerId: null, (Guid.NewGuid(), TicketAttendeeStatus.Valid));
        await SaveAllAsync();
        var (ticketing, paid, tickets) = SeedCheckoutSale(active: true);

        var orders = await _service.GetTicketOrdersAsync();

        orders.Should().HaveCount(2);
        orders.Single(o => !o.IsCheckout).IsCurrentEvent.Should().BeFalse();
        var checkoutOrder = orders.Single(o => o.IsCheckout);
        checkoutOrder.Id.Should().Be(paid.Id);
        checkoutOrder.IsCurrentEvent.Should().BeTrue();
        checkoutOrder.VendorEventId.Should().Be(ticketing.EventSettingsId.ToString());
        checkoutOrder.Attendees.Select(a => (a.Id, a.Status)).Should().BeEquivalentTo(
            [(tickets[0].Id, TicketAttendeeStatus.Valid), (tickets[1].Id, TicketAttendeeStatus.Void)]);
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_UnconfiguredCheckout_KeepsVendorHistorical()
    {
        SetCurrentEvent("ev_test");
        SeedOrder("ord_2026", "ev_test", buyerId: null, (Guid.NewGuid(), TicketAttendeeStatus.Valid));
        await SaveAllAsync();
        SeedCheckoutSale(active: false);

        var orders = await _service.GetTicketOrdersAsync();

        orders.Single(o => !o.IsCheckout).IsCurrentEvent.Should().BeFalse();
        orders.Should().HaveCount(2);
        orders.Single(o => o.IsCheckout).IsCurrentEvent.Should().BeFalse();
    }

    [HumansFact]
    public async Task BarcodeLookup_CheckoutTicket_Resolves()
    {
        var (_, _, tickets) = SeedCheckoutSale(active: true);

        var hit = await _service.FindCurrentEventAttendeeByBarcodeAsync($" {tickets[0].Barcode} ");

        hit!.Id.Should().Be(tickets[0].Id);
        hit.MatchedUserId.Should().Be(tickets[0].HolderUserId);
    }

    [HumansFact]
    public async Task GetWhoHasntBoughtAsync_CheckoutHolder_HasTicket()
    {
        var holder = CreateUser("Holder", "holder@example.com");
        var lastYear = CreateUser("Last Year", "lastyear@example.com");
        SetCurrentEvent("ev_test");
        SeedOrder("ord_2026", "ev_test", buyerId: null, (lastYear.Id, TicketAttendeeStatus.Valid));
        await SaveAllAsync();
        WireWhoHasntBoughtDependencies(holder, lastYear);
        SeedCheckoutSale(active: true, holderId: holder.Id);

        var result = await _service.GetWhoHasntBoughtAsync(null, null, null, null, 1, 25);

        result.Humans.Should().Contain(h => h.UserId == holder.Id && h.HasTicket);
        result.Humans.Should().Contain(h => h.UserId == lastYear.Id && !h.HasTicket);
    }

    [HumansFact]
    public async Task GetSalesAggregatesAsync_CheckoutOrders_CountBesideVendor()
    {
        await TicketsDb.TicketOrders.AddAsync(
            MakeOrder("ord_tt", TicketPaymentStatus.Paid, Instant.FromUtc(2027, 1, 4, 10, 0), 315m, 0m, 28.64m, 1, 0m));
        await SaveAllAsync();
        var (_, paid, _) = SeedCheckoutSale(active: true, refundedMinor: 2500);

        var aggregates = await _service.GetSalesAggregatesAsync();

        var january = aggregates.MonthlySales.Should().ContainSingle().Subject;
        january.OrderCount.Should().Be(2);
        january.TicketsSold.Should().Be(2);
        january.GrossRevenue.Should().Be(315m + 220m);
        january.Donations.Should().Be(20m);
        january.RefundedGross.Should().Be(25m);
        january.StripeFees.Should().Be(4m);
        january.TicketIncomeInclVat.Should().Be(315m + 200m);
        aggregates.ByTicketType.Should().ContainEquivalentOf(
            new { TicketTypeName = "Wave 1", Price = 225m, TicketsSold = 1 });
        aggregates.WeeklySales.Sum(w => w.GrossRevenue).Should().Be(535m);
        paid.State.Should().Be(TicketCheckoutOrderState.Paid);
    }

    [HumansFact]
    public async Task GetDashboardStatsAsync_CheckoutOrders_AddToTotals()
    {
        await TicketsDb.TicketOrders.AddAsync(
            MakeOrder("ord_tt", TicketPaymentStatus.Paid, Instant.FromUtc(2027, 1, 4, 10, 0), 315m, 0m, 28.64m, 1, 0m));
        await SaveAllAsync();
        var (_, paid, _) = SeedCheckoutSale(active: true);

        var stats = await _service.GetDashboardStatsAsync();

        stats.TicketsSold.Should().Be(2);
        stats.Revenue.Should().Be(315m + 245m);
        stats.TotalStripeFees.Should().Be(4m);
        stats.FeesByPaymentMethod.Should().ContainEquivalentOf(
            new { PaymentMethod = "card", OrderCount = 1, TotalAmount = 245m, TotalStripeFees = 4m });
        stats.RecentOrders.Should().Contain(o => o.Amount == 245m && o.IsMatched && o.PurchasedAt == paid.PaidAt);
    }

    /// <summary>
    /// One 2027 event: a paid order (ticket 225 at 10% VAT plus a 20 donation, fee 4) holding a valid ticket and a resold
    /// one, and an expired order that never counts.
    /// </summary>
    private (TicketingSettings Ticketing, TicketCheckoutOrder Paid, List<TicketCheckoutTicket> Tickets) SeedCheckoutSale(
        bool active, Guid? holderId = null, long refundedMinor = 0)
    {
        var ticketing = new TicketingSettings { Id = Guid.NewGuid(), EventSettingsId = Guid.NewGuid() };
        var paidAt = Instant.FromUtc(2027, 1, 2, 9, 0);
        var paid = new TicketCheckoutOrder
        {
            Id = Guid.NewGuid(),
            TicketingSettingsId = ticketing.Id,
            BuyerUserId = Guid.NewGuid(),
            BuyerName = "Ana Buyer",
            BuyerEmail = "ana@example.com",
            State = TicketCheckoutOrderState.Paid,
            TotalMinor = 24500,
            RefundedMinor = refundedMinor,
            FeeMinor = 400,
            PaymentMethod = "card",
            PaidAt = paidAt,
            CreatedAt = paidAt,
            Lines =
            [
                new TicketCheckoutOrderLine { Kind = OrderLineKind.Ticket, AmountMinor = 22500, VatRate = 0.10m },
                new TicketCheckoutOrderLine { Kind = OrderLineKind.Donation, AmountMinor = 2000 },
            ],
        };
        var expired = new TicketCheckoutOrder
        {
            Id = Guid.NewGuid(),
            TicketingSettingsId = ticketing.Id,
            State = TicketCheckoutOrderState.Expired,
            TotalMinor = 22500,
            CreatedAt = paidAt,
        };
        List<TicketCheckoutTicket> tickets =
        [
            new() { Id = Guid.NewGuid(), OrderId = paid.Id, TicketingSettingsId = ticketing.Id, HolderUserId = holderId ?? Guid.NewGuid(),
                HolderName = "Ana Buyer", Barcode = "HUM-VALID", WaveName = "Wave 1", PricePaidMinor = 22500, State = TicketCheckoutTicketState.Valid },
            new() { Id = Guid.NewGuid(), OrderId = paid.Id, TicketingSettingsId = ticketing.Id, HolderUserId = Guid.NewGuid(),
                HolderName = "Old Holder", Barcode = "HUM-RESOLD", WaveName = "Wave 1", PricePaidMinor = 22500, State = TicketCheckoutTicketState.Resold },
        ];
        _checkout.ListTicketingSettingsAsync(Arg.Any<CancellationToken>()).Returns([ticketing]);
        _checkout.GetOrdersForSettingsAsync(ticketing.Id, Arg.Any<CancellationToken>()).Returns([paid, expired]);
        _checkout.GetTicketsForSettingsAsync(ticketing.Id, Arg.Any<CancellationToken>()).Returns(tickets);
        _shiftManagementService.GetActiveEventSettings().Returns(new EventSettingsInfo(
            active ? ticketing.EventSettingsId : Guid.NewGuid(), "Nowhere 2027", 2027, "Europe/Madrid",
            new LocalDate(2027, 7, 1), -10, 5, 9, new Dictionary<int, int>(), null, null));
        return (ticketing, paid, tickets);
    }

    [HumansFact]
    public async Task BarcodeLookup_RetiredMirror_ReturnsNoTicket()
    {
        SetCurrentEvent("ev_test");
        var now = Instant.FromUtc(2026, 6, 1, 0, 0);
        var current = MakeOrder("current", TicketPaymentStatus.Paid, now, 100m, 0m, 0m, 1, 0m);
        var past = MakeOrder("past", TicketPaymentStatus.Paid, now, 100m, 0m, 0m, 1, 0m);
        past.VendorEventId = "ev_past";
        past.Attendees.Single().VendorEventId = "ev_past";
        current.Attendees.Single().Barcode = "same-code";
        past.Attendees.Single().Barcode = "same-code";
        await TicketsDb.TicketOrders.AddRangeAsync([past, current]);
        await SaveAllAsync();

        var hit = await _service.FindCurrentEventAttendeeByBarcodeAsync(
            " same-code ");

        hit.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_VoidWithTransfer_CarriesRecipient()
    {
        var attendeeId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var decidedAt = Instant.FromUtc(2026, 5, 10, 14, 0);

        var order = new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_transfer",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 100m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_test",
            PurchasedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
            Attendees =
            [
                new TicketAttendee
                {
                    Id = attendeeId,
                    VendorTicketId = "tkt_void",
                    TicketOrderId = orderId,
                    TicketOrder = null!,
                    AttendeeName = "Original Holder",
                    TicketTypeName = "Full Week",
                    Price = 100m,
                    Status = TicketAttendeeStatus.Void,
                    Barcode = "BC-001",
                    VendorEventId = "ev_test",
                    SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
                }
            ]
        };

        TicketsDb.TicketOrders.Add(order);
        await SaveAllAsync();

        var transfer = new TicketTransferRequest
        {
            Id = Guid.NewGuid(),
            OriginalTicketAttendeeId = attendeeId,
            SenderUserId = Guid.NewGuid(),
            ReceiverUserId = Guid.NewGuid(),
            ReceiverLegalName = "Alice Smith",
            ReceiverEmail = "alice@example.com",
            SenderReason = "Can't attend",
            Status = TicketTransferStatus.Approved,
            RequestedAt = Instant.FromUtc(2026, 5, 1, 10, 0),
            DecidedAt = decidedAt,
        };

        _transferRepo.GetApprovedAsync(Arg.Any<CancellationToken>())
            .Returns([transfer]);

        var result = await _service.GetTicketOrdersAsync();

        var attendeeInfo = result.Should().ContainSingle().Which
            .Attendees.Should().ContainSingle().Subject;

        attendeeInfo.Barcode.Should().Be("BC-001");
        attendeeInfo.TransferredToName.Should().Be("Alice Smith");
        attendeeInfo.TransferredAt.Should().Be(decidedAt);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ReassignAsync_Writes_ShareOneTransaction(bool failTransferWrite)
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        SeedOrder("ord_merge", "ev_old", from, (from, TicketAttendeeStatus.Valid));
        await SaveAllAsync();
        var probe = new MergeTransactionProbe();
        var options = new DbContextOptionsBuilder<TicketsDbContext>(
                (DbContextOptions<TicketsDbContext>)TicketsDb.GetService<IDbContextOptions>())
            .AddInterceptors(probe).Options;
        var transferRepository = Substitute.For<ITicketTransferRepository>();
        transferRepository.ReassignUserAsync(from, to).Returns(_ =>
        {
            probe.Observe();
            return failTransferWrite
                ? Task.FromException(new IOException("transfer reassignment failed"))
                : Task.CompletedTask;
        });
        var service = new TicketQueryService(FixedOrgTimeZone.Madrid,
            new TicketRepository(new TestDbContextFactory<TicketsDbContext>(options), Clock),
            transferRepository, _campaignService, _userService, _userEmailService, _teamService,
            Substitute.For<IGovernanceService>(), _shiftManagementService, _auditLog, Clock,
            _participations, _checkout, TestTicketsCaller.Create(Caller));

        if (failTransferWrite)
        {
            Func<Task> merge = () => service.ReassignAsync(from, to, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);
            await merge.Should().ThrowAsync<IOException>();
        }
        else
        {
            await service.ReassignAsync(from, to, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);
            await using var read = await TicketsDbFactory.CreateDbContextAsync();
            (await read.TicketOrders.SingleAsync()).MatchedUserId.Should().Be(to);
            (await read.TicketAttendees.SingleAsync()).MatchedUserId.Should().Be(to);
        }

        probe.TransactionIds.Should().HaveCount(2).And.NotContainNulls();
        probe.TransactionIds.Distinct(StringComparer.Ordinal).Should().ContainSingle();
        probe.CompletedStatus.Should().Be(failTransferWrite ? TransactionStatus.Aborted : TransactionStatus.Committed);
        Transaction.Current.Should().BeNull();
        await transferRepository.Received(1).ReassignUserAsync(from, to);
    }

    private sealed class MergeTransactionProbe : SaveChangesInterceptor
    {
        public List<string?> TransactionIds { get; } = [];
        public TransactionStatus? CompletedStatus { get; private set; }

        public void Observe()
        {
            var transaction = Transaction.Current;
            if (TransactionIds.Count == 0 && transaction is not null)
                transaction.TransactionCompleted += (_, completed) =>
                    CompletedStatus = completed.Transaction!.TransactionInformation.Status;
            TransactionIds.Add(transaction?.TransactionInformation.LocalIdentifier);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Observe();
            return ValueTask.FromResult(result);
        }
    }

    private void SetCurrentEvent(string vendorEventId) =>
        TicketsDb.TicketSyncStates.Add(new TicketSyncState { Id = 1, VendorEventId = vendorEventId });

    private void SeedOrder(
        string vendorOrderId, string vendorEventId, Guid? buyerId,
        params (Guid? UserId, TicketAttendeeStatus Status)[] attendees)
    {
        var orderId = Guid.NewGuid();
        var syncedAt = Instant.FromUtc(2026, 3, 1, 10, 0);
        TicketsDb.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = vendorOrderId,
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = 100m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = vendorEventId,
            PurchasedAt = syncedAt,
            SyncedAt = syncedAt,
            MatchedUserId = buyerId,
            Attendees = attendees.Select((a, i) => new TicketAttendee
            {
                Id = Guid.NewGuid(),
                VendorTicketId = $"{vendorOrderId}_tkt_{i}",
                TicketOrderId = orderId,
                TicketOrder = null!,
                AttendeeName = "Attendee",
                TicketTypeName = "General",
                Price = 100m,
                Status = a.Status,
                MatchedUserId = a.UserId,
                VendorEventId = vendorEventId,
                SyncedAt = syncedAt,
            }).ToList(),
        });
    }

    private void WireWhoHasntBoughtDependencies(params User[] users)
    {
        var allUsers = users.ToList();
        var userIds = users.Select(u => u.Id).ToList();

        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyCollection<UserInfo>>(
                allUsers.Select(u => UserInfoFixtures.FromUser(u,
                    profile: UserFixtures.Profile())).ToList()));

        _teamService.GetTeamAsync(SystemTeamIds.Volunteers, Arg.Any<CancellationToken>())
            .Returns(VolunteersTeam(userIds));

        _userEmailService.GetNotificationEmailsByUserIdsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(users.ToDictionary(u => u.Id, u => u.Email ?? string.Empty));

        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());

        _shiftManagementService.GetActiveEventSettings()
            .Returns((EventSettingsInfo?)null);
    }

    private static User CreateUser(string name, string email)
    {
        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            DisplayName = name,
            Email = email,
            UserName = email,
            NormalizedEmail = email.ToUpperInvariant(),
            NormalizedUserName = email.ToUpperInvariant(),
        };
        user.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Email = email,
            IsVerified = true,
            IsPrimary = true,
        });
        return user;
    }

    private static TicketOrder MakeOrder(
        string vendorOrderId,
        TicketPaymentStatus paymentStatus,
        Instant purchasedAt,
        decimal totalAmount,
        decimal donationAmount,
        decimal vatAmount,
        int ticketCount,
        decimal vipPremiumPerTicket,
        Guid? id = null,
        Func<int, Guid>? attendeeId = null)
    {
        var orderId = id ?? Guid.NewGuid();
        var attendees = Enumerable.Range(1, ticketCount)
            .Select(i => new TicketAttendee
            {
                Id = attendeeId?.Invoke(i) ?? Guid.NewGuid(),
                VendorTicketId = $"{vendorOrderId}_tkt_{i}",
                TicketOrderId = orderId,
                TicketOrder = null!,
                AttendeeName = $"Attendee {i}",
                TicketTypeName = vipPremiumPerTicket > 0 ? "VIP" : "Full Week",
                Price = TicketConstants.VipThresholdEuros + vipPremiumPerTicket,
                Status = TicketAttendeeStatus.Valid,
                VendorEventId = "ev_test",
                SyncedAt = purchasedAt,
            })
            .ToList();

        return new TicketOrder
        {
            Id = orderId,
            VendorOrderId = vendorOrderId,
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            TotalAmount = totalAmount,
            DonationAmount = donationAmount,
            VatAmount = vatAmount,
            Currency = "EUR",
            PaymentStatus = paymentStatus,
            VendorEventId = "ev_test",
            PurchasedAt = purchasedAt,
            SyncedAt = purchasedAt,
            Attendees = attendees,
        };
    }

    private static TicketAttendee MakeAttendee(Guid orderId, string vendorTicketId, string ticketTypeName) =>
        new()
        {
            Id = Guid.NewGuid(),
            VendorTicketId = vendorTicketId,
            TicketOrderId = orderId,
            TicketOrder = null!,
            AttendeeName = ticketTypeName,
            TicketTypeName = ticketTypeName,
            Price = 100m,
            Status = TicketAttendeeStatus.Valid,
            VendorEventId = "ev_test",
            SyncedAt = Instant.FromUtc(2026, 3, 1, 10, 0),
        };

    private static TicketAttendee MakePricedAttendee(
        Guid orderId, string vendorTicketId, string ticketTypeName,
        decimal price, TicketAttendeeStatus status) =>
        new()
        {
            Id = Guid.NewGuid(),
            VendorTicketId = vendorTicketId,
            TicketOrderId = orderId,
            TicketOrder = null!,
            AttendeeName = vendorTicketId,
            TicketTypeName = ticketTypeName,
            Price = price,
            Status = status,
            VendorEventId = "ev_test",
            SyncedAt = Instant.FromUtc(2026, 3, 2, 10, 0),
        };

    private static TeamInfo VolunteersTeam(IEnumerable<Guid> userIds) =>
        new(
            SystemTeamIds.Volunteers,
            "Volunteers",
            null,
            "volunteers",
            IsActive: true,
            IsSystemTeam: true,
            SystemTeamType.Volunteers,
            RequiresApproval: false,
            IsPublicPage: false,
            IsHidden: false,
            IsPromotedToDirectory: false,
            Instant.FromUtc(2026, 1, 1, 0, 0),
            userIds.Select(userId => new TeamMemberInfo(
                    Guid.NewGuid(), userId, string.Empty, null,
                    TeamMemberRole.Member, Instant.FromUtc(2026, 1, 1, 0, 0)))
                .ToList());
}
