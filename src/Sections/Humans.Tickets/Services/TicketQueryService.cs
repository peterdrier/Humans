using System.Globalization;
using Humans.Audit.Contracts;
using NodaTime;
using Humans.Base.Extensions;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Budget.Contracts;
using Humans.Users.Contracts;
using Humans.Campaigns.Contracts;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Services.Checkout;
using Humans.Tickets.Services.Dtos;
using Humans.Gdpr.Contracts;
using Humans.Governance.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Tickets.Services;

internal sealed class TicketQueryService(
    IOrgTimeZone orgTimeZone,
    ITicketRepository ticketRepository,
    ITicketTransferRepository ticketTransferRepository,
    IBudgetService budgetService,
    ICampaignService campaignService,
    IUserService userService,
    IUserEmailService userEmailService,
    ITeamService teamService,
    IGovernanceService governanceService,
    ISettingsService settingsService,
    IAuditLogService auditLog,
    IClock clock,
    IEventParticipationRepository participations,
    ITicketCheckoutService checkout,
    TicketsCaller ticketsCaller) : ITicketManagement
{
    public async Task<IReadOnlyList<EventParticipationInfo>> GetParticipationsAsync(
        Guid userId, CancellationToken ct = default)
    {
        var info = await userService.GetUserInfoAsync(userId, ct);
        var id = info?.Id ?? userId;
        return await ToParticipationInfosAsync(await participations.GetByUserIdAsync(id, ct), ct);
    }

    public async Task<IReadOnlyList<EventParticipationInfo>> GetAllParticipationsAsync(CancellationToken ct = default) =>
        await ToParticipationInfosAsync(await participations.GetAllAsync(ct), ct);

    /// <summary>An unstamped row reads as its year's earliest event, the one the data migration will stamp.</summary>
    private async Task<List<EventParticipationInfo>> ToParticipationInfosAsync(
        IReadOnlyList<EventParticipation> rows, CancellationToken ct)
    {
        var events = rows.Any(r => r.EventSettingsId is null)
            ? await settingsService.GetAllEventSettingsAsync(ct)
            : [];
        return [.. rows.Where(r => r.Status is not null).Select(r => new EventParticipationInfo(
            r.UserId,
            r.EventSettingsId ?? EventParticipationService.PickEventForYear(events, r.Year)?.Id,
            r.Year, r.Status!.Value, r.Source, r.DeclaredAt, r.CheckedInAt))];
    }

    public async Task<IReadOnlyList<TicketOrderInfo>> GetTicketOrdersAsync(CancellationToken ct = default) =>
        MergeOrders(await GetVendorTicketOrdersAsync(ct), await GetCheckoutTicketOrdersAsync(ct));

    /// <summary>
    /// An event sells through Ticket Tailor or through checkout, never both: once the active event has ticketing
    /// settings, no Ticket Tailor order is current, so last year's mirror never counts as this year's sales.
    /// </summary>
    internal static IReadOnlyList<TicketOrderInfo> MergeOrders(
        IEnumerable<TicketOrderInfo> vendor, CheckoutTicketOrders checkout) =>
    [
        .. vendor.Select(o => checkout.ActiveEventSellsInHumans && o.IsCurrentEvent ? o with { IsCurrentEvent = false } : o),
        .. checkout.Orders,
    ];

    public async Task<CheckoutTicketOrders> GetCheckoutTicketOrdersAsync(CancellationToken ct = default)
    {
        var sales = await LoadCheckoutSalesAsync(ct);
        var activeEventId = settingsService.GetActiveEventSettings()?.Id;
        return new CheckoutTicketOrders(
            [.. sales.SelectMany(s => s.Orders.Select(o => CheckoutOrderProjection.ToOrderInfo(
                o, s.TicketsByOrder[o.Id], s.Ticketing.EventSettingsId, activeEventId)))],
            ActiveEventSellsInHumans: sales.Any(s => s.Ticketing.EventSettingsId == activeEventId));
    }

    private async Task<List<CheckoutSale>> LoadCheckoutSalesAsync(CancellationToken ct)
    {
        var sales = new List<CheckoutSale>();
        foreach (var ticketing in await checkout.ListTicketingSettingsAsync(ct))
        {
            var orders = (await checkout.GetOrdersForSettingsAsync(ticketing.Id, ct))
                .Where(CheckoutOrderProjection.Counts)
                .ToList();
            var tickets = orders.Count == 0 ? [] : await checkout.GetTicketsForSettingsAsync(ticketing.Id, ct);
            sales.Add(new CheckoutSale(ticketing, orders, tickets.ToLookup(t => t.OrderId)));
        }
        return sales;
    }

    public async Task<IReadOnlyList<TicketOrderInfo>> GetVendorTicketOrdersAsync(CancellationToken ct = default)
    {
        var syncState = await ticketRepository.GetSyncStateAsync(ct);
        var currentEventId = syncState?.VendorEventId;
        var orders = await ticketRepository.GetAllOrdersWithAttendeesAsync(ct);

        var approved = await ticketTransferRepository.GetApprovedAsync(ct);
        var transfersByAttendee = approved
            .GroupBy(t => t.OriginalTicketAttendeeId)
            .ToDictionary(g => g.Key, g => g.MaxBy(t => t.DecidedAt)!);

        return orders.Select(o => Project(o, currentEventId, transfersByAttendee)).ToList();
    }

    public async Task<TicketAttendeeInfo?> FindCurrentEventAttendeeByBarcodeAsync(
        string? barcode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return null;
        return FindCurrentEventAttendeeByBarcode(await GetTicketOrdersAsync(ct), barcode);
    }

    internal static TicketAttendeeInfo? FindCurrentEventAttendeeByBarcode(
        IReadOnlyList<TicketOrderInfo> orders, string barcode)
    {
        var code = barcode.Trim();
        return orders.Where(o => o.IsCurrentEvent)
            .SelectMany(o => o.Attendees)
            .FirstOrDefault(a => string.Equals(a.Barcode, code, StringComparison.Ordinal));
    }

    public async Task<List<string>> GetAvailableTicketTypesAsync(CancellationToken ct = default)
    {
        var types = await ticketRepository.GetDistinctTicketTypesAsync(ct);
        return types.ToList();
    }

    public async Task<OrdersPageResult> GetOrdersPageAsync(
        string? search, string sortBy, bool sortDesc,
        int page, int pageSize,
        string? filterPaymentStatus, string? filterTicketType, bool? filterMatched, CancellationToken ct = default)
    {
        TicketPaymentStatus? parsedStatus = null;
        if (!string.IsNullOrEmpty(filterPaymentStatus) &&
            Enum.TryParse<TicketPaymentStatus>(filterPaymentStatus, true, out var paymentStatus))
        {
            parsedStatus = paymentStatus;
        }

        var (rows, totalCount) = await ticketRepository.GetOrdersPageAsync(
            search, sortBy, sortDesc, page, pageSize,
            parsedStatus, filterTicketType, filterMatched, ct);

        return new OrdersPageResult { Rows = rows.ToList(), TotalCount = totalCount };
    }

    public async Task<AttendeesPageResult> GetAttendeesPageAsync(
        string? search, string sortBy, bool sortDesc,
        int page, int pageSize,
        string? filterTicketType, string? filterStatus, bool? filterMatched, string? filterOrderId,
        bool filterMultipleTickets = false, CancellationToken ct = default)
    {
        TicketAttendeeStatus? parsedStatus = null;
        if (!string.IsNullOrEmpty(filterStatus) &&
            Enum.TryParse<TicketAttendeeStatus>(filterStatus, true, out var status))
        {
            parsedStatus = status;
        }

        var (rows, totalCount) = await ticketRepository.GetAttendeesPageAsync(
            search, sortBy, sortDesc, page, pageSize,
            filterTicketType, parsedStatus, filterMatched, filterOrderId, filterMultipleTickets, ct);

        return new AttendeesPageResult { Rows = rows.ToList(), TotalCount = totalCount };
    }

    public async Task<List<AttendeeExportRow>> GetAttendeeExportDataAsync(CancellationToken ct = default)
    {
        var actorUserId = await ticketsCaller.RequireTicketsAdminAsync(ct);
        var rows = await ticketRepository.GetAttendeeExportDataAsync(ct);
        await auditLog.LogAsync(TicketsAuditActions.TicketAttendeesExported, "Tickets", Guid.Empty,
            $"Attendee list exported: {rows.Count} rows", actorUserId);
        return rows.ToList();
    }

    public async Task<List<OrderExportRow>> GetOrderExportDataAsync(CancellationToken ct = default)
    {
        var actorUserId = await ticketsCaller.RequireTicketsAdminAsync(ct);
        var rows = await ticketRepository.GetOrderExportDataAsync(ct);
        await auditLog.LogAsync(TicketsAuditActions.TicketOrdersExported, "Tickets", Guid.Empty,
            $"Order list exported: {rows.Count} rows", actorUserId);
        return rows.ToList();
    }

    public async Task<List<DonationExportRow>> GetDonationExportDataAsync(CancellationToken ct = default)
    {
        var actorUserId = await ticketsCaller.RequireAdminAsync(ct);
        var orders = (await ticketRepository.GetOrderExportDataAsync(ct))
            .Where(o => string.Equals(o.PaymentStatus, nameof(TicketPaymentStatus.Paid), StringComparison.Ordinal));

        var rows = new List<DonationExportRow>();
        foreach (var o in orders)
        {
            var date = o.PurchasedAt.InZone(OrgZone).Date.ToInvariantDate();
            if (o.VipDonations > 0)
                rows.Add(new DonationExportRow(o.PurchasedAt, date, o.VendorOrderId, o.BuyerName, o.BuyerEmail, DonationExportRow.VipTicket, o.VipDonations));
            if (o.DonationAmount > 0)
                rows.Add(new DonationExportRow(o.PurchasedAt, date, o.VendorOrderId, o.BuyerName, o.BuyerEmail, DonationExportRow.SeparateDonation, o.DonationAmount));
        }

        // Humans orders, on any ticketing platform: each donation line is one row, never refunded.
        var humansOrders = new List<TicketCheckoutOrder>();
        foreach (var ticketing in await checkout.ListTicketingSettingsAsync(ct))
            humansOrders.AddRange((await checkout.GetOrdersForSettingsAsync(ticketing.Id, ct))
                .Where(o => o.State == TicketCheckoutOrderState.Paid));
        foreach (var o in humansOrders.OrderBy(o => o.PaidAt))
        {
            var paidAt = o.PaidAt ?? o.UpdatedAt;
            var date = paidAt.InZone(OrgZone).Date.ToInvariantDate();
            foreach (var line in o.Lines.Where(l => l.Kind == OrderLineKind.Donation))
                rows.Add(new DonationExportRow(paidAt, date, o.Reference, o.BuyerName, o.BuyerEmail,
                    $"Donation: {line.DonationPurpose ?? "General"}", line.AmountMinor / 100m));
        }

        rows = rows.OrderBy(r => r.PurchasedAt).ToList();

        await auditLog.LogAsync(
            TicketsAuditActions.TicketDonationsExported,
            "Tickets", Guid.Empty,
            description: string.Create(CultureInfo.InvariantCulture, $"Donor list exported: {rows.Count} donation rows, {rows.Sum(r => r.Amount):F2} EUR"),
            actorUserId: actorUserId);

        return rows;
    }

    private static TicketOrderInfo Project(
        TicketOrder o, string? currentEventId,
        IReadOnlyDictionary<Guid, TicketTransferRequest> transfersByAttendee) => new(
        Id: o.Id,
        BuyerEmail: o.BuyerEmail,
        TotalAmount: o.TotalAmount,
        PaymentStatus: o.PaymentStatus,
        VendorEventId: o.VendorEventId,
        PurchasedAt: o.PurchasedAt,
        MatchedUserId: o.MatchedUserId,
        IsCurrentEvent: !string.IsNullOrEmpty(currentEventId)
            && string.Equals(o.VendorEventId, currentEventId, StringComparison.Ordinal),
        Attendees: o.Attendees.Select(a =>
        {
            transfersByAttendee.TryGetValue(a.Id, out var tr);
            var hasTransfer = a.Status == TicketAttendeeStatus.Void && tr is not null;
            return new TicketAttendeeInfo(
                Id: a.Id,
                AttendeeName: a.AttendeeName,
                AttendeeEmail: a.AttendeeEmail,
                TicketTypeName: a.TicketTypeName,
                Status: a.Status,
                MatchedUserId: a.MatchedUserId,
                Barcode: a.Barcode,
                TransferredToName: hasTransfer ? tr!.ReceiverLegalName : null,
                TransferredAt: hasTransfer ? tr!.DecidedAt : null,
                CheckedInAt: a.CheckedInAt);
        }).ToList(),
        StripeFee: o.StripeFee,
        ApplicationFee: o.ApplicationFee,
        FeeTax: o.FeeTax);

    private const string SalesRecordRetention =
        "Partially retained: the order/attendee row itself (amount, currency, ticket type, " +
        "payment status, dates) is a sales record backing the association's books — Código de " +
        "Comercio Art. 30 and Ley 58/2003 Art. 66, GDPR Art. 17(3)(b). Every identifier on it " +
        "is erased: BuyerName/BuyerEmail and AttendeeName/AttendeeEmail are overwritten with " +
        "tombstones, MatchedUserId is dropped, and the free text on their ticket-transfer " +
        "requests is cleared.";

    internal static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [TicketOrders] = SalesRecordRetention,
            [TicketAttendeeMatches] = SalesRecordRetention
        };

    public async Task EraseForUserAsync(Guid userId, CancellationToken ct)
    {
        await ticketRepository.EraseUserPiiAsync(userId, ct);
        await ticketTransferRepository.ErasePiiForUserAsync(userId, ct);
    }

    public async Task<WhoHasntBoughtResult> GetWhoHasntBoughtAsync(
        string? search, string? filterTeam, string? filterTier, string? filterTicketStatus,
        int page, int pageSize, CancellationToken ct = default)
    {
        var matchedUserIds = await GetCurrentEventTicketHolderIdsAsync(ct);

        var allUsers = await userService.GetAllUserInfosAsync(ct).ConfigureAwait(false);
        var volunteerTeam = await teamService.GetTeamAsync(SystemTeamIds.Volunteers, ct);
        var volunteerUserIds = volunteerTeam?.Members.Select(m => m.UserId).ToHashSet() ?? [];

        var candidateIds = allUsers
            .Where(u => volunteerUserIds.Contains(u.Id))
            .Select(u => u.Id)
            .ToList();

        var activeEvent = settingsService.GetActiveEventSettings();
        HashSet<Guid> notAttendingSet = [];
        if (activeEvent is not null)
        {
            notAttendingSet = (await GetAllParticipationsAsync(ct))
                .Where(ep => ep.EventSettingsId == activeEvent.Id && ep.Status == ParticipationStatus.NotAttending)
                .Select(ep => ep.UserId)
                .ToHashSet();
        }

        candidateIds = candidateIds.Where(id => !notAttendingSet.Contains(id)).ToList();
        if (candidateIds.Count == 0)
        {
            return new WhoHasntBoughtResult
            {
                Humans = [],
                TotalCount = 0,
                AvailableTeams = [],
            };
        }

        var emailsById = await userEmailService.GetNotificationEmailsByUserIdsAsync(candidateIds, ct);
        var candidateIdSet = candidateIds.ToHashSet();
        var teamsByIdLookup = await teamService.GetTeamsAsync(ct);
        var teamsByUser = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var team in teamsByIdLookup.Values
            .Where(t => t.IsActive && t.SystemTeamType == SystemTeamType.None && !t.IsHidden))
        {
            foreach (var member in team.Members.Where(m => candidateIdSet.Contains(m.UserId)))
            {
                if (!teamsByUser.TryGetValue(member.UserId, out var names))
                {
                    names = new List<string>();
                    teamsByUser[member.UserId] = names;
                }
                ((List<string>)names).Add(team.Name);
            }
        }

        var usersById = allUsers.ToDictionary(u => u.Id);
        var tiers = await governanceService.GetMembershipTiersAsync(ct);

        var rows = candidateIds
            .Where(id => usersById.TryGetValue(id, out var u) && u.Profile is not null)
            .Select(id =>
            {
                var user = usersById[id];
                emailsById.TryGetValue(id, out var email);
                teamsByUser.TryGetValue(id, out var teamNames);

                return new WhoHasntBoughtRow
                {
                    UserId = id,
                    HasTicket = matchedUserIds.Contains(id),
                    Name = user.BurnerName,
                    Email = email ?? string.Empty,
                    TeamNames = teamNames ?? [],
                    Tier = tiers.GetValueOrDefault(id, MembershipTier.Volunteer),
                };
            })
            .ToList();

        // Search all verified emails so admins can find secondary-address purchases.
        HashSet<Guid>? emailMatchUserIds = null;
        if (search.HasSearchTerm(1))
        {
            var term = search.Trim();
            emailMatchUserIds = allUsers
                .Where(u => u.UserEmails.Any(e => e.IsVerified && e.Email.ContainsOrdinalIgnoreCase(term)))
                .Select(u => u.Id)
                .ToHashSet();
        }

        var filtered = FilterWhoHasntBoughtRows(
            rows, filterTicketStatus, filterTeam, filterTier, search, emailMatchUserIds);

        var totalCount = filtered.Count;
        var pagedHumans = filtered
            .Skip((int)Math.Clamp(((long)page - 1) * pageSize, 0, int.MaxValue))
            .Take(pageSize)
            .Select(r => new WhoHasntBoughtRowDto
            {
                UserId = r.UserId,
                HasTicket = r.HasTicket,
                Email = r.Email,
                Teams = string.Join(", ", r.TeamNames),
                Tier = r.Tier,
            })
            .ToList();

        var availableTeams = rows
            .SelectMany(r => r.TeamNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new WhoHasntBoughtResult
        {
            Humans = pagedHumans,
            TotalCount = totalCount,
            AvailableTeams = availableTeams,
        };
    }

    private sealed class WhoHasntBoughtRow
    {
        public required Guid UserId { get; init; }
        public required bool HasTicket { get; init; }
        public required string Name { get; init; }
        public required string Email { get; init; }
        public required IReadOnlyList<string> TeamNames { get; init; }
        public required MembershipTier Tier { get; init; }
    }

    private static List<WhoHasntBoughtRow> FilterWhoHasntBoughtRows(
        IEnumerable<WhoHasntBoughtRow> rows,
        string? filterTicketStatus,
        string? filterTeam,
        string? filterTier,
        string? search,
        IReadOnlySet<Guid>? emailMatchUserIds = null)
    {
        IEnumerable<WhoHasntBoughtRow> filtered = rows;

        if (string.Equals(filterTicketStatus, "bought", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(r => r.HasTicket);
        else if (string.Equals(filterTicketStatus, "not_bought", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(r => !r.HasTicket);

        if (!string.IsNullOrEmpty(filterTeam))
            filtered = filtered.Where(r =>
                r.TeamNames.Any(tn => string.Equals(tn, filterTeam, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrEmpty(filterTier) &&
            Enum.TryParse<MembershipTier>(filterTier, ignoreCase: true, out var parsedTier))
        {
            filtered = filtered.Where(r => r.Tier == parsedTier);
        }

        if (search.HasSearchTerm(1))
        {
            filtered = filtered.Where(r =>
                r.Name.ContainsOrdinalIgnoreCase(search) ||
                r.Email.ContainsOrdinalIgnoreCase(search) ||
                (emailMatchUserIds is not null && emailMatchUserIds.Contains(r.UserId)));
        }

        return filtered.ToList();
    }

    private async Task<HashSet<Guid>> GetCurrentEventTicketHolderIdsAsync(CancellationToken ct)
    {
        var checkoutOrders = await GetCheckoutTicketOrdersAsync(ct);
        var ids = checkoutOrders.Orders
            .Where(o => o.IsCurrentEvent)
            .SelectMany(o => o.Attendees)
            .Where(a => a.Status == TicketAttendeeStatus.Valid && a.MatchedUserId is not null)
            .Select(a => a.MatchedUserId!.Value)
            .ToHashSet();
        if (checkoutOrders.ActiveEventSellsInHumans)
            return ids;

        var syncState = await ticketRepository.GetSyncStateAsync(ct);
        if (syncState is null || string.IsNullOrEmpty(syncState.VendorEventId))
            return ids;

        ids.UnionWith(await ticketRepository.GetEventTicketHolderUserIdsAsync(syncState.VendorEventId, ct));
        return ids;
    }

    public async Task<TicketDashboardStats> GetDashboardStatsAsync(CancellationToken ct = default)
    {
        // Crash recovery: a sync stuck in Running for 30 minutes resets.
        var now = clock.GetCurrentInstant();
        var staleThreshold = now - Duration.FromMinutes(30);
        var syncState = await ticketRepository.ResetStaleRunningStateAsync(
            olderThan: staleThreshold,
            now: now,
            errorMessage: "Sync state was stuck in Running for >30 minutes (likely crash). Auto-reset.", ct);

        var totals = await ticketRepository.GetDashboardTotalsAsync(ct);
        var checkoutSales = await LoadCheckoutSalesAsync(ct);
        var checkoutPaid = CheckoutOrderProjection.SalesRows(checkoutSales).Where(r => r.Paid is not null).ToList();

        var revenue = totals.GrossRevenue + checkoutPaid.Sum(r => r.Paid!.TotalAmount);
        var totalStripeFees = totals.TotalStripeFees + checkoutPaid.Sum(r => r.Paid!.StripeFee ?? 0m);
        var totalAppFees = totals.TotalApplicationFees;
        var ticketsSold = totals.TicketsSold + checkoutPaid.Sum(r => r.Paid!.AttendeeCount);
        // Stripe keeps fee VAT and withheld tax like the fees, so they reduce the payout too.
        var netRevenue = revenue - totalStripeFees - totalAppFees - totals.TotalFeeTax - totals.TotalWithheldTax;
        var grossAvgPrice = ticketsSold > 0 ? revenue / ticketsSold : 0;
        var unmatchedCount = totals.UnmatchedOrderCount;

        // A checkout order's fee was charged on its whole total, so the effective rate reads against that.
        var feeData = (await ticketRepository.GetPaidOrderPaymentMethodsAsync(ct))
            .Concat(checkoutPaid.Where(r => r.Order.PaymentMethod is not null).Select(r => new PaidOrderPaymentMethodRow
            {
                PaymentMethod = r.Order.PaymentMethod,
                TotalAmount = r.Order.TotalMinor / 100m,
                StripeFee = r.Paid!.StripeFee,
            }));

        var feesByMethod = feeData
            .GroupBy(
                o => o.PaymentMethodDetail != null ? $"{o.PaymentMethod}/{o.PaymentMethodDetail}" : o.PaymentMethod!,
                StringComparer.Ordinal)
            .Select(g =>
            {
                var totalAmt = g.Sum(o => o.TotalAmount);
                var totalStripe = g.Sum(o => o.StripeFee ?? 0m);
                return new FeeBreakdownByMethod
                {
                    PaymentMethod = g.Key,
                    OrderCount = g.Count(),
                    TotalAmount = totalAmt,
                    TotalStripeFees = totalStripe,
                    TotalApplicationFees = g.Sum(o => o.ApplicationFee ?? 0m),
                    EffectiveRate = totalAmt > 0 ? Math.Round(totalStripe / totalAmt * 100, 2) : 0,
                };
            })
            .ToList();

        var orderDates = (await ticketRepository.GetOrderDateAttendeeCountsAsync(ct))
            .Concat(checkoutPaid.Select(r => new OrderDateAndCount
            {
                PurchasedAt = r.Paid!.PurchasedAt,
                AttendeeCount = r.Paid.AttendeeCount,
            }));

        var salesByDate = orderDates
            .GroupBy(o => o.PurchasedAt.InUtc().Date)
            .ToDictionary(g => g.Key, g => g.Sum(o => o.AttendeeCount));

        var dailySalesPoints = new List<DailySales>();
        if (salesByDate.Count > 0)
        {
            var startDate = salesByDate.Keys.Min();
            var endDate = salesByDate.Keys.Max();
            var allDays = new List<(LocalDate Date, int Count)>();

            for (var d = startDate; d <= endDate; d = d.PlusDays(1))
                allDays.Add((d, salesByDate.GetValueOrDefault(d, 0)));

            for (var i = 0; i < allDays.Count; i++)
            {
                var (date, count) = allDays[i];
                var windowStart = Math.Max(0, i - 6);
                var window = allDays.Skip(windowStart).Take(i - windowStart + 1);
                var rollingAvg = window.Average(d => (decimal)d.Count);

                dailySalesPoints.Add(new DailySales
                {
                    Date = date.ToInvariantDate(),
                    TicketsSold = count,
                    RollingAverage = Math.Round(rollingAvg, 1),
                });
            }
        }

        var recentOrders = (await ticketRepository.GetRecentOrdersAsync(count: RecentOrderCount, ct))
            .Concat(checkoutSales.SelectMany(s => s.Orders.Select(o => new RecentOrder
            {
                BuyerName = o.BuyerName,
                TicketCount = s.TicketsByOrder[o.Id].Count(),
                Amount = (o.TotalMinor - CheckoutOrderProjection.ReturnedMinor(o)) / 100m,
                Currency = o.Currency,
                PurchasedAt = CheckoutOrderProjection.PurchasedAt(o),
                IsMatched = true,
                PaymentStatus = CheckoutOrderProjection.PaymentStatus(o),
            })))
            // arch:db-sort-ok top-N selector over both order sources
            .OrderByDescending(o => o.PurchasedAt)
            .Take(RecentOrderCount);

        return new TicketDashboardStats
        {
            TicketsSold = ticketsSold,
            Revenue = revenue,
            TotalStripeFees = totalStripeFees,
            TotalApplicationFees = totalAppFees,
            TotalFeeTax = totals.TotalFeeTax,
            TotalWithheldTax = totals.TotalWithheldTax,
            NetRevenue = netRevenue,
            GrossAveragePrice = grossAvgPrice,
            UnmatchedOrderCount = unmatchedCount,
            FeesByPaymentMethod = feesByMethod,
            DailySalesPoints = dailySalesPoints,
            RecentOrders = recentOrders.ToList(),
            SyncStatus = syncState?.SyncStatus ?? TicketSyncStatus.Idle,
            SyncError = syncState?.LastError,
            LastSyncAt = syncState?.LastSyncAt,
        };
    }

    private const int RecentOrderCount = 10;

    public async Task<BreakEvenResult> CalculateBreakEvenAsync(
        int ticketsSold,
        decimal grossRevenue,
        string currency,
        bool canAccessFinance,
        int fallbackTarget, CancellationToken ct = default)
    {
        if (ticketsSold <= 0 || grossRevenue <= 0)
            return new BreakEvenResult { Target = fallbackTarget };

        var activeBudgetYear = await budgetService.GetActiveYearAsync(ct);
        if (activeBudgetYear is null)
            return new BreakEvenResult { Target = fallbackTarget };

        var summary = budgetService.ComputeBudgetSummary(activeBudgetYear.Groups);
        var plannedExpenses = Math.Abs(summary.TotalExpenses);
        if (plannedExpenses <= 0)
            return new BreakEvenResult { Target = fallbackTarget };

        // break-even = sold + ceil((plannedExpenses - revenue) / avgPrice)
        var grossAverageTicketPrice = grossRevenue / ticketsSold;
        var remainingExpenses = Math.Max(0m, plannedExpenses - grossRevenue);
        long remainingTicketsToSell = 0;
        if (remainingExpenses > 0)
        {
            var remainingTicketCount = Math.Ceiling(remainingExpenses / grossAverageTicketPrice);
            remainingTicketsToSell = remainingTicketCount > int.MaxValue
                ? int.MaxValue
                : decimal.ToInt32(remainingTicketCount);
        }

        var breakEvenTarget = ticketsSold + remainingTicketsToSell;
        var target = breakEvenTarget > int.MaxValue ? int.MaxValue : (int)breakEvenTarget;

        var detail = canAccessFinance
            ? string.Create(CultureInfo.CurrentCulture, $"{currency} {remainingExpenses:N2} remaining expenses / {currency} {grossAverageTicketPrice:N2} gross avg. per ticket = {remainingTicketsToSell:N0} tickets still to sell")
            : null;

        return new BreakEvenResult { Target = target, Detail = detail };
    }

    public async Task<CodeTrackingData> GetCodeTrackingDataAsync(string? search, CancellationToken ct = default)
    {
        var campaignData = await campaignService.GetCodeTrackingAsync(ct);

        var campaignSummaries = campaignData.Campaigns
            .Select(c => new CampaignCodeSummaryDto
            {
                CampaignId = c.CampaignId,
                CampaignTitle = c.CampaignTitle,
                CreatedAt = c.CreatedAt,
                TotalGrants = c.TotalGrants,
                Redeemed = c.Redeemed,
                RedemptionRate = c.TotalGrants > 0
                    ? Math.Round(c.Redeemed * 100m / c.TotalGrants, 1)
                    : 0,
            })
            .ToList();

        IEnumerable<CampaignCodeTrackingGrant> allGrants = campaignData.Grants;
        var trimmed = search?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            allGrants = allGrants.Where(g =>
                (g.Code?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false) ||
                g.RecipientName.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        var ordersWithCodes = await ticketRepository.GetOrdersWithDiscountCodesAsync(ct);
        var orderByCode = ordersWithCodes
            .GroupBy(o => o.DiscountCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var codeRows = allGrants.Select(g =>
        {
            var code = g.Code;
            orderByCode.TryGetValue(code ?? string.Empty, out var matchedOrder);
            return new CodeDetailDto
            {
                Code = code ?? "—",
                RecipientUserId = g.UserId,
                CampaignTitle = g.CampaignTitle,
                Status = g.RedeemedAt is not null ? "Redeemed" : "Pending",
                RedeemedAt = g.RedeemedAt,
                RedeemedByName = matchedOrder?.BuyerName,
                RedeemedByEmail = matchedOrder?.BuyerEmail,
                RedeemedOrderVendorId = matchedOrder?.VendorOrderId,
            };
        }).ToList();

        var totalSent = campaignSummaries.Sum(c => c.TotalGrants);
        var totalRedeemed = campaignSummaries.Sum(c => c.Redeemed);

        return new CodeTrackingData
        {
            TotalCodesSent = totalSent,
            CodesRedeemed = totalRedeemed,
            CodesUnused = totalSent - totalRedeemed,
            RedemptionRate = totalSent > 0 ? Math.Round(totalRedeemed * 100m / totalSent, 1) : 0,
            Campaigns = campaignSummaries,
            Codes = codeRows,
        };
    }

    private DateTimeZone OrgZone => orgTimeZone.Zone;

    /// <summary>
    /// The org time zone, the zone the association books in, so a 00:30 UTC purchase on the 1st lands in the right month.
    /// </summary>
    private (int Year, int Month) MonthKey(Instant purchasedAt)
    {
        var d = purchasedAt.InZone(OrgZone).Date;
        return (d.Year, d.Month);
    }

    public async Task<TicketSalesAggregates> GetSalesAggregatesAsync(CancellationToken ct = default)
    {
        var checkoutRows = CheckoutOrderProjection.SalesRows(await LoadCheckoutSalesAsync(ct));
        var orders = (await ticketRepository.GetPaidOrderSalesRowsAsync(ct))
            .Concat(checkoutRows.Where(r => r.Paid is not null).Select(r => r.Paid!))
            .ToList();

        var weeklySales = orders
            .GroupBy(o =>
            {
                var date = o.PurchasedAt.InUtc().Date;
                var monday = date.PlusDays(-(int)date.DayOfWeek + 1);
                return monday;
            })
            .Select(g =>
            {
                var monday = g.Key;
                var sunday = monday.PlusDays(6);
                return new WeeklySalesAggregate
                {
                    WeekStart = monday,
                    WeekLabel = $"{monday.ToWeekdayDayMonth()} – {sunday.ToWeekdayDayMonth()}",
                    TicketsSold = g.Sum(o => o.AttendeeCount),
                    GrossRevenue = g.Sum(o => o.TotalAmount),
                    OrderCount = g.Count(),
                    Donations = g.Sum(o => o.DonationAmount),
                    VatAmount = g.Sum(o => o.VatAmount),
                    VipDonations = g.Sum(o => o.VipDonations),
                };
            })
            .ToList();

        var quarterlySales = orders
            .GroupBy(o =>
            {
                var date = o.PurchasedAt.InUtc().Date;
                var quarter = (date.Month - 1) / 3 + 1;
                return (date.Year, quarter);
            })
            .Select(g => new QuarterlySalesAggregate
            {
                QuarterLabel = $"Q{g.Key.quarter} {g.Key.Year}",
                Year = g.Key.Year,
                Quarter = g.Key.quarter,
                TicketsSold = g.Sum(o => o.AttendeeCount),
                GrossRevenue = g.Sum(o => o.TotalAmount),
                OrderCount = g.Count(),
                Donations = g.Sum(o => o.DonationAmount),
                VatAmount = g.Sum(o => o.VatAmount),
                VipDonations = g.Sum(o => o.VipDonations),
            })
            .ToList();

        var refunded = (await ticketRepository.GetRefundedOrderRowsAsync(ct))
            .Concat(checkoutRows.Where(r => r.Refunded is not null).Select(r => r.Refunded!));
        var refundedByMonth = refunded
            .GroupBy(r => MonthKey(r.PurchasedAt))
            .ToDictionary(g => g.Key, g => g.ToList());
        var paidByMonth = orders.GroupBy(o => MonthKey(o.PurchasedAt)).ToDictionary(g => g.Key, g => g.ToList());
        var monthlySales = paidByMonth.Keys.Union(refundedByMonth.Keys)
            .Select(k =>
            {
                var paid = paidByMonth.GetValueOrDefault(k) ?? [];
                var refundedRows = refundedByMonth.GetValueOrDefault(k) ?? [];
                return new MonthlySalesAggregate
                {
                    MonthLabel = new YearMonth(k.Year, k.Month).ToInvariantYearMonth(),
                    OrderCount = paid.Count,
                    TicketsSold = paid.Sum(o => o.AttendeeCount),
                    GrossRevenue = paid.Sum(o => o.TotalAmount),
                    Donations = paid.Sum(o => o.DonationAmount),
                    VipDonations = paid.Sum(o => o.VipDonations),
                    VatAmount = paid.Sum(o => o.VatAmount),
                    // Built per order like ComputeOrderVat's base. TotalAmount can't stand in: a transfer voids a
                    // seat and adds a live replacement at the same price without changing the order total.
                    TicketIncomeInclVat = paid.Sum(o =>
                        Math.Max(0m, o.LiveSeatGross - o.VipDonations - o.DiscountAmount)),
                    // A refund returns the gross, never the processing fees already charged.
                    StripeFees = paid.Sum(o => o.StripeFee ?? 0m) + refundedRows.Sum(r => r.StripeFee ?? 0m),
                    ApplicationFees = paid.Sum(o => o.ApplicationFee ?? 0m)
                                      + refundedRows.Sum(r => r.ApplicationFee ?? 0m),
                    FeeTax = paid.Sum(o => o.FeeTax ?? 0m) + refundedRows.Sum(r => r.FeeTax ?? 0m),
                    WithheldTax = paid.Sum(o => o.WithheldTax ?? 0m) + refundedRows.Sum(r => r.WithheldTax ?? 0m),
                    RefundedGross = refundedRows.Sum(r => r.TotalAmount),
                };
            })
            .ToList();

        var attendees = (await ticketRepository.GetPaidAttendeeTypePriceRowsAsync(ct))
            .Concat(checkoutRows.Where(r => r.Paid is not null).SelectMany(r => r.Tickets.Where(t => t.IsHeld))
                .Select(t => new PaidAttendeeTypePriceRow
                {
                    TicketTypeName = TicketGateLookup.Label(t),
                    Price = t.PricePaidMinor / 100m,
                }));

        var byTicketType = attendees
            .GroupBy(a => (a.TicketTypeName, a.Price))
            .Select(g => new TicketTypeSalesAggregate
            {
                TicketTypeName = g.Key.TicketTypeName,
                Price = g.Key.Price,
                TicketsSold = g.Count(),
                FaceValue = g.Sum(a => a.Price),
            })
            .ToList();

        return new TicketSalesAggregates
        {
            WeeklySales = weeklySales,
            QuarterlySales = quarterlySales,
            MonthlySales = monthlySales,
            ByTicketType = byTicketType,
            ByDiscountCampaign = await BuildDiscountCampaignAggregatesAsync(ct),
        };
    }

    /// <summary>
    /// One row per campaign that granted codes, used or not, so the granted column totals org-wide. Redeemed codes
    /// with no matching grant collapse into one unattributed row.
    /// </summary>
    private async Task<List<DiscountCampaignAggregate>> BuildDiscountCampaignAggregatesAsync(CancellationToken ct)
    {
        var campaignData = await campaignService.GetCodeTrackingAsync(ct);
        var campaignIds = campaignData.Campaigns.Select(c => c.CampaignId).ToHashSet();

        var campaignByCode = campaignData.Grants
            .Where(g => !string.IsNullOrWhiteSpace(g.Code) && campaignIds.Contains(g.CampaignId))
            .GroupBy(g => g.Code!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().CampaignId, StringComparer.OrdinalIgnoreCase);

        var paidDiscountOrders = (await ticketRepository.GetOrdersWithDiscountCodesAsync(ct))
            .Where(o => o.IsPaid)
            .ToList();

        var usageByCampaign = paidDiscountOrders
            .Where(o => campaignByCode.ContainsKey(o.DiscountCode))
            .GroupBy(o => campaignByCode[o.DiscountCode])
            .ToDictionary(
                g => g.Key,
                g => (Used: g.Count(), Total: g.Sum(o => o.DiscountAmount ?? 0m)));

        var rows = campaignData.Campaigns
            .Where(c => c.TotalGrants > 0)
            .Select(c =>
            {
                usageByCampaign.TryGetValue(c.CampaignId, out var usage);
                return new DiscountCampaignAggregate
                {
                    CampaignTitle = c.CampaignTitle,
                    CreatedAt = c.CreatedAt,
                    CodesGranted = c.TotalGrants,
                    CodesUsed = usage.Used,
                    TotalDiscount = usage.Total,
                };
            })
            .ToList();

        var unattributed = paidDiscountOrders
            .Where(o => !campaignByCode.ContainsKey(o.DiscountCode))
            .ToList();
        if (unattributed.Count > 0)
        {
            var total = unattributed.Sum(o => o.DiscountAmount ?? 0m);
            rows.Add(new DiscountCampaignAggregate
            {
                CampaignTitle = "No campaign (vendor codes)",
                CodesGranted = null,
                CodesUsed = unattributed.Count,
                TotalDiscount = total,
            });
        }

        return rows;
    }

    public async Task<UserTicketHoldings> GetUserTicketHoldingsAsync(
        Guid userId, CancellationToken ct = default)
    {
        var orders = await ticketRepository.GetOrdersMatchedToUserAsync(userId, ct);
        var orderCount = orders.Count;
        var orderSummaries = orders.Select(o => new UserTicketOrderSummary(
            o.BuyerName,
            o.PurchasedAt,
            o.Attendees.Count,
            o.TotalAmount,
            o.Currency)).ToList();
        var openTicketOrderIds = orders
            .Where(o => o.PaymentStatus is TicketPaymentStatus.Paid or TicketPaymentStatus.Pending)
            .Select(o => o.Id)
            .ToList();

        var attendees = await ticketRepository.GetAttendeesVisibleToUserAsync(userId, ct);
        var tickets = attendees
            // Never fall back to the order buyer: that leaks tickets across accounts.
            .Where(a => a.MatchedUserId == userId)
            .Select(a => new UserTicketHoldingRow(
                a.AttendeeName,
                a.AttendeeEmail,
                a.Status))
            .ToList();

        var ticketCount = await ComputeUserTicketCountAsync(userId, ct);
        var syncState = await ticketRepository.GetSyncStateAsync(ct);
        var hasCurrentEventTicket = syncState is not null
            && !string.IsNullOrEmpty(syncState.VendorEventId)
            && await ticketRepository.HasEventTicketAsync(userId, syncState.VendorEventId, ct);
        var postEventHoldDate = await GetPostEventHoldDateAsync(userId, hasCurrentEventTicket, ct);

        return new UserTicketHoldings(
            orderCount,
            tickets,
            hasCurrentEventTicket,
            ticketCount,
            postEventHoldDate)
        {
            OrderSummaries = orderSummaries,
            OpenTicketOrderIds = openTicketOrderIds,
        };
    }

    /// <summary>
    /// The latest hold over the active event (a vendor-synced ticket) and every event the person holds a Humans-issued
    /// ticket for; null once all of them are past.
    /// </summary>
    private async Task<Instant?> GetPostEventHoldDateAsync(Guid userId, bool hasCurrentEventTicket, CancellationToken ct)
    {
        var events = new List<EventSettingsInfo>();
        if (hasCurrentEventTicket && settingsService.GetActiveEventSettings() is { } activeEvent)
            events.Add(activeEvent);

        var heldSettingsIds = (await checkout.GetTicketsForHolderAsync(userId, ct))
            .Where(t => t.IsHeld)
            .Select(t => t.TicketingSettingsId)
            .Distinct();
        foreach (var settingsId in heldSettingsIds)
        {
            if (await checkout.GetTicketingSettingsAsync(settingsId, ct) is { } ticketing
                && await settingsService.GetEventSettingsByIdAsync(ticketing.EventSettingsId, ct) is { } ev)
                events.Add(ev);
        }

        var now = clock.GetCurrentInstant();
        var holdDays = await ticketRepository.GetPostEventHoldDaysAsync(ct);
        return events.Select(ev => PostEventHoldDate(ev, holdDays))
            .Where(hold => hold > now)
            .Select(hold => (Instant?)hold)
            .Max();
    }

    /// <summary>
    /// A ticket holder's deletion waits until <paramref name="holdDays"/> after the event's strike (use case H19); the
    /// event's personal data is erased at the platform from then on.
    /// </summary>
    internal static Instant PostEventHoldDate(EventSettingsInfo ev, int holdDays) =>
        ev.GateOpeningDate.PlusDays(ev.StrikeEndOffset + 1 + holdDays).AtStartOfDayInZone(ev.TimeZone).ToInstant();

    private async Task<int> ComputeUserTicketCountAsync(Guid userId, CancellationToken ct)
    {
        // Attendees only: buyers don't count for themselves.
        var matchedCount = await ticketRepository
            .CountValidAttendeesMatchedToUserAsync(userId, ct);
        if (matchedCount > 0)
            return matchedCount;

        // Same verified-email index the sync matches with, so an alias verified by two users counts for neither.
        var attendeeEmails = await ticketRepository.GetValidAttendeeEmailsAsync(ct);
        if (attendeeEmails.Count == 0)
            return 0;

        var (lookup, _) = VerifiedEmailLookup.Build(await userService.GetAllUserInfosAsync(ct));
        return attendeeEmails.Count(email => lookup.TryGetValue(email, out var owner) && owner == userId);
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(
        Guid userId, CancellationToken ct)
    {
        var orders = await ticketRepository.GetOrdersMatchedToUserAsync(userId, ct);
        var ordersSlice = new UserDataSlice(TicketOrders, orders.Select(o => new
        {
            o.BuyerName,
            o.BuyerEmail,
            o.TotalAmount,
            o.Currency,
            PaymentStatus = o.PaymentStatus.ToString(),
            o.DiscountCode,
            PurchasedAt = o.PurchasedAt.ToIso8601(),
        }).ToList());

        var attendees = await ticketRepository.GetAttendeesMatchedToUserAsync(userId, ct);
        var attendeesSlice = new UserDataSlice(TicketAttendeeMatches, attendees.Select(a => new
        {
            a.AttendeeName,
            a.AttendeeEmail,
            a.TicketTypeName,
            a.Price,
            Status = a.Status.ToString(),
        }).ToList());

        return [ordersSlice, attendeesSlice];
    }

    internal const string TicketOrders = "TicketOrders";
    internal const string TicketAttendeeMatches = "TicketAttendeeMatches";
}
