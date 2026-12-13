using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using Humans.Tickets.Domain;

namespace Humans.Tickets.Tests.Data;

public sealed class TicketRepositoryTests : IDisposable
{
    private readonly TicketsDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly TicketRepository _repo;

    public TicketRepositoryTests()
    {
        var options = TestDbOptions.InMemory<TicketsDbContext>();
        _dbContext = new TicketsDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        _repo = new TicketRepository(new TestDbContextFactory<TicketsDbContext>(options), _clock);

        _dbContext.TicketSyncStates.Add(new TicketSyncState
        {
            Id = 1,
            SyncStatus = TicketSyncStatus.Idle,
            VendorEventId = string.Empty,
        });
        _dbContext.SaveChanges();
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task TicketPages_LargePageDoesNotWrapToEarlierRows(bool attendees)
    {
        var now = _clock.GetCurrentInstant();
        var order = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "order",
            VendorEventId = "event",
            BuyerName = "Human",
            BuyerEmail = "human@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            PurchasedAt = now,
            SyncedAt = now,
        };
        _dbContext.TicketOrders.Add(order);
        _dbContext.TicketAttendees.Add(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            TicketOrderId = order.Id,
            VendorTicketId = "ticket",
            VendorEventId = "event",
            AttendeeName = "Human",
            Status = TicketAttendeeStatus.Valid,
            SyncedAt = now,
        });
        await _dbContext.SaveChangesAsync();
        async Task<(int Count, int Total)> ReadPageAsync(int page)
        {
            if (attendees)
            {
                var result = await _repo.GetAttendeesPageAsync(null, "name", false, page, 50, null, null, null, null, false);
                return (result.Rows.Count, result.TotalCount);
            }
            var orders = await _repo.GetOrdersPageAsync(null, "date", false, page, 50, null, null, null);
            return (orders.Rows.Count, orders.TotalCount);
        }
        (await ReadPageAsync(1)).Should().Be((1, 1));
        (await ReadPageAsync(int.MaxValue)).Should().Be((0, 1));
    }

    [HumansFact]
    public async Task GetSyncStateAsync_ReturnsSingletonRow()
    {
        var state = await _repo.GetSyncStateAsync();

        state.Should().NotBeNull();
        state.Id.Should().Be(1);
        state.SyncStatus.Should().Be(TicketSyncStatus.Idle);
    }

    [HumansFact(Timeout = 10000)]
    public async Task UpsertOrdersAsync_MixedRows_InsertsOrUpdates()
    {
        var existing = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_existing",
            BuyerName = "Old Name",
            BuyerEmail = "old@example.com",
            TotalAmount = 10m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };
        _dbContext.TicketOrders.Add(existing);
        await _dbContext.SaveChangesAsync();

        var updatedExisting = new TicketOrder
        {
            Id = existing.Id,
            VendorOrderId = "ord_existing",
            BuyerName = "New Name",
            BuyerEmail = "new@example.com",
            TotalAmount = 99m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };
        var brandNew = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_new",
            BuyerName = "Brand New",
            BuyerEmail = "new@example.com",
            TotalAmount = 50m,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Pending,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };

        await _repo.UpsertOrdersAsync(new List<TicketOrder> { updatedExisting, brandNew });

        var rows = await _dbContext.TicketOrders.AsNoTracking()
            .OrderBy(o => o.VendorOrderId).ToListAsync();
        rows.Should().HaveCount(2);
        rows[0].VendorOrderId.Should().Be("ord_existing");
        rows[0].BuyerName.Should().Be("New Name");
        rows[0].TotalAmount.Should().Be(99m);
        rows[1].VendorOrderId.Should().Be("ord_new");
    }

    [HumansFact]
    public async Task GetUnmatchedActiveAttendeesAsync_MixedRows_ReturnsActiveUnmatched()
    {
        var orderId = Guid.NewGuid();
        var eventId = "evt_123";

        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_1",
            VendorEventId = eventId,
            BuyerEmail = "buyer@x.com",
            BuyerName = "Buyer",
            TotalAmount = 0,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });

        var includedId = Guid.NewGuid();
        await _dbContext.TicketAttendees.AddRangeAsync(
            new TicketAttendee
            {
                Id = includedId,
                TicketOrderId = orderId,
                VendorEventId = eventId,
                VendorTicketId = "tkt_valid_unmatched",
                AttendeeEmail = "a@x.com",
                Status = TicketAttendeeStatus.Valid,
                MatchedUserId = null,
                SyncedAt = _clock.GetCurrentInstant(),
            },
            new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorEventId = eventId,
                VendorTicketId = "tkt_voided",
                AttendeeEmail = "b@x.com",
                Status = TicketAttendeeStatus.Void,
                MatchedUserId = null,
                SyncedAt = _clock.GetCurrentInstant(),
            },
            new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorEventId = eventId,
                VendorTicketId = "tkt_matched",
                AttendeeEmail = "c@x.com",
                Status = TicketAttendeeStatus.Valid,
                MatchedUserId = Guid.NewGuid(),
                SyncedAt = _clock.GetCurrentInstant(),
            },
            new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorEventId = eventId,
                VendorTicketId = "tkt_no_email",
                AttendeeEmail = null,
                Status = TicketAttendeeStatus.Valid,
                MatchedUserId = null,
                SyncedAt = _clock.GetCurrentInstant(),
            },
            new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorEventId = "other_event",
                VendorTicketId = "tkt_other_event",
                AttendeeEmail = "d@x.com",
                Status = TicketAttendeeStatus.Valid,
                MatchedUserId = null,
                SyncedAt = _clock.GetCurrentInstant(),
            });
        await _dbContext.SaveChangesAsync();

        var result = await _repo.GetUnmatchedActiveAttendeesAsync(eventId);

        result.Should().HaveCount(1);
        result.Single().Id.Should().Be(includedId);
    }

    [HumansFact]
    public async Task GetUnmatchedActiveAttendees_ErasedContacts_ExcludesProvisioningCandidates()
    {
        var now = _clock.GetCurrentInstant();
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "erasure_import",
            VendorEventId = "event",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            PurchasedAt = now,
            SyncedAt = now,
        });
        var contacts = new (string Name, string Email, Instant? ErasedAt)[]
        {
            ("Original name", "original@example.com", now),
            (TicketPiiTombstone.Name, "legacy@example.com", null),
            ("Legacy name", TicketPiiTombstone.EmailFor(Guid.NewGuid()).ToUpperInvariant(), null),
            ("Live contact", "live@example.com", null),
        };
        foreach (var contact in contacts)
        {
            _dbContext.TicketAttendees.Add(new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorTicketId = contact.Email,
                VendorEventId = "event",
                AttendeeName = contact.Name,
                AttendeeEmail = contact.Email,
                PiiErasedAt = contact.ErasedAt,
                Status = TicketAttendeeStatus.CheckedIn,
                SyncedAt = now,
            });
        }
        await _dbContext.SaveChangesAsync();

        var candidates = await _repo.GetUnmatchedActiveAttendeesAsync(
            "event");

        candidates.Should().ContainSingle().Which.AttendeeEmail.Should().Be("live@example.com");
    }

    [HumansFact]
    public async Task GetUnmatchedActiveAttendeesAsync_IncludesCheckedInAttendees()
    {
        var orderId = Guid.NewGuid();
        var eventId = "evt_ci";
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_ci",
            VendorEventId = eventId,
            BuyerEmail = "buyer@x.com",
            BuyerName = "Buyer",
            TotalAmount = 0,
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });

        var includedId = Guid.NewGuid();
        _dbContext.TicketAttendees.Add(new TicketAttendee
        {
            Id = includedId,
            TicketOrderId = orderId,
            VendorEventId = eventId,
            VendorTicketId = "tkt_ci",
            AttendeeEmail = "ci@x.com",
            Status = TicketAttendeeStatus.CheckedIn,
            MatchedUserId = null,
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        var result = await _repo.GetUnmatchedActiveAttendeesAsync(eventId);

        result.Should().ContainSingle(a => a.Id == includedId);
    }

    [HumansTheory]
    [Xunit.InlineData("xyz34Qy5", "XYZ34qY5")]
    [Xunit.InlineData("ITEM.[+]_50%", "item.[+]_50%")]
    public async Task GetAttendeesPageAsync_SearchByBarcode_ReturnsOnlyMatchingAttendee(string barcode, string search)
    {
        using var culture = new CultureScope("tr");
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_bc",
            VendorEventId = "ev_bc",
            BuyerEmail = "buyer@bc.com",
            BuyerName = "Buyer",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });

        var barcodeId = Guid.NewGuid();
        await _dbContext.TicketAttendees.AddRangeAsync(
            new TicketAttendee
            {
                Id = barcodeId,
                TicketOrderId = orderId,
                VendorEventId = "ev_bc",
                VendorTicketId = "tkt_with_barcode",
                AttendeeName = "Alice",
                Status = TicketAttendeeStatus.Valid,
                Barcode = barcode,
                SyncedAt = _clock.GetCurrentInstant(),
            },
            new TicketAttendee
            {
                Id = Guid.NewGuid(),
                TicketOrderId = orderId,
                VendorEventId = "ev_bc",
                VendorTicketId = "tkt_no_barcode",
                AttendeeName = "Bob",
                Status = TicketAttendeeStatus.Valid,
                Barcode = null,
                SyncedAt = _clock.GetCurrentInstant(),
            });
        await _dbContext.SaveChangesAsync();

        var (rows, totalCount) = await _repo.GetAttendeesPageAsync(
            search: search,
            sortBy: "name",
            sortDesc: false,
            page: 1,
            pageSize: 50,
            filterTicketType: null,
            filterStatus: null,
            filterMatched: null,
            filterOrderId: null,
            filterMultipleTickets: false);

        totalCount.Should().Be(1);
        rows.Should().ContainSingle(r => r.AttendeeName == "Alice");
    }

    [HumansFact]
    public async Task GetOrdersPageAsync_Search_IsLiteral()
    {
        using var culture = new CultureScope("tr");
        var orders = Enumerable.Range(0, 3).Select(index => new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = $"order-{index}",
            VendorEventId = "event",
            BuyerName = index < 2 ? "ITEM.[+]_50%" : "Other",
            BuyerEmail = "buyer@example.test",
            Currency = "EUR",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        }).ToList();
        _dbContext.TicketOrders.AddRange(orders);
        await _dbContext.SaveChangesAsync();

        var (rows, totalCount) = await _repo.GetOrdersPageAsync(
            "item.[+]_50%", "date", false, 1, 1, null, null, null);

        totalCount.Should().Be(2);
        orders.Take(2).Select(order => order.VendorOrderId).Should().Contain(rows.Should().ContainSingle().Which.VendorOrderId);
    }

    [HumansFact]
    public async Task GetAttendeesPageAsync_DuplicateEmails_IgnoreCulture()
    {
        using var culture = new CultureScope("tr");
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "order",
            VendorEventId = "event",
            BuyerName = "Buyer",
            BuyerEmail = "buyer@example.test",
            Currency = "EUR",
            PurchasedAt = _clock.GetCurrentInstant(),
        });
        var matchedId = Guid.NewGuid();
        (Guid? User, string Email)[] identities =
        [
            (null, "INDIGO@example.test"), (null, "indigo@example.test"), (null, "other@example.test"),
            (matchedId, "first@example.test"), (matchedId, "second@example.test"), (Guid.NewGuid(), "indigo@example.test"),
        ];
        var attendees = identities.Select((identity, index) => new TicketAttendee
        {
            Id = Guid.NewGuid(),
            TicketOrderId = orderId,
            VendorTicketId = $"ticket-{index}",
            VendorEventId = "event",
            AttendeeName = $"Human {index}",
            AttendeeEmail = identity.Email,
            MatchedUserId = identity.User,
            Status = TicketAttendeeStatus.Valid,
        }).ToList();
        _dbContext.TicketAttendees.AddRange(attendees);
        await _dbContext.SaveChangesAsync();

        var (rows, totalCount) = await _repo.GetAttendeesPageAsync(
            null, "name", false, 1, 50, null, null, null, null, true);

        totalCount.Should().Be(4);
        rows.Select(row => row.AttendeeName).Should().BeEquivalentTo(new[] { 0, 1, 3, 4 }.Select(index => attendees[index].AttendeeName));
    }

    [HumansFact]
    public async Task UpsertOrdersAsync_ErasedRow_DoesNotRestorePii()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_erase",
            BuyerName = "Real Name",
            BuyerEmail = "real@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            MatchedUserId = userId,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        await _repo.EraseUserPiiAsync(userId);

        var vendorPayload = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_erase",
            BuyerName = "Real Name",
            BuyerEmail = "real@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Refunded,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };
        await _repo.UpsertOrdersAsync([vendorPayload]);

        var reloaded = await _dbContext.TicketOrders.AsNoTracking()
            .SingleAsync(o => o.VendorOrderId == "ord_erase");
        reloaded.BuyerName.Should().Be(TicketPiiTombstone.Name);
        reloaded.BuyerEmail.Should().Be(TicketPiiTombstone.EmailFor(userId));
        reloaded.PaymentStatus.Should().Be(TicketPaymentStatus.Refunded, "non-PII fields must keep syncing");
    }

    [HumansFact]
    public async Task UpsertAttendeesAsync_ErasedRow_DoesNotRestorePii()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_for_attendee",
            BuyerEmail = "b@e.com",
            BuyerName = "B",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        _dbContext.TicketAttendees.Add(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_erase",
            TicketOrderId = orderId,
            AttendeeName = "Real Attendee",
            AttendeeEmail = "attendee@example.com",
            VendorEventId = "ev_1",
            Status = TicketAttendeeStatus.Valid,
            MatchedUserId = userId,
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        await _repo.EraseUserPiiAsync(userId);

        var vendorPayload = new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_erase",
            TicketOrderId = orderId,
            AttendeeName = "Real Attendee",
            AttendeeEmail = "attendee@example.com",
            VendorEventId = "ev_1",
            Status = TicketAttendeeStatus.CheckedIn,
            SyncedAt = _clock.GetCurrentInstant(),
        };
        await _repo.UpsertAttendeesAsync([vendorPayload]);

        var reloaded = await _dbContext.TicketAttendees.AsNoTracking()
            .SingleAsync(a => a.VendorTicketId == "tkt_erase");
        reloaded.AttendeeName.Should().Be(TicketPiiTombstone.Name);
        reloaded.AttendeeEmail.Should().Be(TicketPiiTombstone.EmailFor(userId));
        reloaded.Status.Should().Be(TicketAttendeeStatus.CheckedIn, "non-PII fields must keep syncing");
    }

    [HumansFact]
    public async Task UpsertOrdersAsync_NonErasedRow_TakesVendorName()
    {
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_not_erased",
            BuyerName = "Old Name",
            BuyerEmail = "old@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        var vendorPayload = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_not_erased",
            BuyerName = "New Vendor Name",
            BuyerEmail = "newvendor@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };
        await _repo.UpsertOrdersAsync([vendorPayload]);

        var reloaded = await _dbContext.TicketOrders.AsNoTracking()
            .SingleAsync(o => o.VendorOrderId == "ord_not_erased");
        reloaded.BuyerName.Should().Be("New Vendor Name");
        reloaded.BuyerEmail.Should().Be("newvendor@example.com");
        reloaded.PiiErasedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task UpsertOrdersAsync_LegacyTombstonedRow_KeepsTombstone()
    {
        // Regression: a row erased before PiiErasedAt existed lands with the column NULL on
        // migration. The guard must still recognise the tombstone via name/email and self-heal
        // the column, not read it as never-erased.
        var userId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_legacy_erased",
            BuyerName = TicketPiiTombstone.Name,
            BuyerEmail = TicketPiiTombstone.EmailFor(userId),
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PiiErasedAt = null,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        var vendorPayload = new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_legacy_erased",
            BuyerName = "Real Vendor Name",
            BuyerEmail = "real@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Refunded,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        };
        await _repo.UpsertOrdersAsync([vendorPayload]);

        var reloaded = await _dbContext.TicketOrders.AsNoTracking()
            .SingleAsync(o => o.VendorOrderId == "ord_legacy_erased");
        reloaded.BuyerName.Should().Be(TicketPiiTombstone.Name);
        reloaded.BuyerEmail.Should().Be(TicketPiiTombstone.EmailFor(userId));
        reloaded.PiiErasedAt.Should().Be(_clock.GetCurrentInstant(), "the guard must self-heal the missing marker");
        reloaded.PaymentStatus.Should().Be(TicketPaymentStatus.Refunded, "non-PII fields must keep syncing");
    }

    [HumansFact]
    public async Task UpsertAttendeesAsync_LegacyTombstonedRow_KeepsTombstone()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = orderId,
            VendorOrderId = "ord_for_legacy_attendee",
            BuyerEmail = "b@e.com",
            BuyerName = "B",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        _dbContext.TicketAttendees.Add(new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_legacy_erased",
            TicketOrderId = orderId,
            AttendeeName = TicketPiiTombstone.Name,
            AttendeeEmail = TicketPiiTombstone.EmailFor(userId),
            VendorEventId = "ev_1",
            Status = TicketAttendeeStatus.Valid,
            PiiErasedAt = null,
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        var vendorPayload = new TicketAttendee
        {
            Id = Guid.NewGuid(),
            VendorTicketId = "tkt_legacy_erased",
            TicketOrderId = orderId,
            AttendeeName = "Real Attendee",
            AttendeeEmail = "attendee@example.com",
            VendorEventId = "ev_1",
            Status = TicketAttendeeStatus.CheckedIn,
            SyncedAt = _clock.GetCurrentInstant(),
        };
        await _repo.UpsertAttendeesAsync([vendorPayload]);

        var reloaded = await _dbContext.TicketAttendees.AsNoTracking()
            .SingleAsync(a => a.VendorTicketId == "tkt_legacy_erased");
        reloaded.AttendeeName.Should().Be(TicketPiiTombstone.Name);
        reloaded.AttendeeEmail.Should().Be(TicketPiiTombstone.EmailFor(userId));
        reloaded.PiiErasedAt.Should().Be(_clock.GetCurrentInstant(), "the guard must self-heal the missing marker");
        reloaded.Status.Should().Be(TicketAttendeeStatus.CheckedIn, "non-PII fields must keep syncing");
    }

    [HumansFact]
    public async Task EraseUserPiiAsync_RunTwice_LeavesPiiErasedAtUnchanged()
    {
        var userId = Guid.NewGuid();
        _dbContext.TicketOrders.Add(new TicketOrder
        {
            Id = Guid.NewGuid(),
            VendorOrderId = "ord_idempotent",
            BuyerName = "Real Name",
            BuyerEmail = "real@example.com",
            Currency = "EUR",
            PaymentStatus = TicketPaymentStatus.Paid,
            VendorEventId = "ev_1",
            MatchedUserId = userId,
            PurchasedAt = _clock.GetCurrentInstant(),
            SyncedAt = _clock.GetCurrentInstant(),
        });
        await _dbContext.SaveChangesAsync();

        await _repo.EraseUserPiiAsync(userId);
        var firstErasedAt = (await _dbContext.TicketOrders.AsNoTracking()
            .SingleAsync(o => o.VendorOrderId == "ord_idempotent")).PiiErasedAt;
        firstErasedAt.Should().NotBeNull();

        // Simulate the row getting re-matched (e.g. ReassignToUserAsync) so a
        // second erasure pass actually reaches it, then advance the clock: the
        // marker must stay put, not jump forward.
        _clock.Advance(Duration.FromHours(1));
        var toReMatch = await _dbContext.TicketOrders
            .SingleAsync(o => o.VendorOrderId == "ord_idempotent");
        toReMatch.MatchedUserId = userId;
        await _dbContext.SaveChangesAsync();

        await _repo.EraseUserPiiAsync(userId);
        var secondErasedAt = (await _dbContext.TicketOrders.AsNoTracking()
            .SingleAsync(o => o.VendorOrderId == "ord_idempotent")).PiiErasedAt;

        secondErasedAt.Should().Be(firstErasedAt, "re-running erasure must not move the timestamp");
    }
}
