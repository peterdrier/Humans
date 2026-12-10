using Humans.Base.Data;
using Humans.Tickets.Contracts;
using Humans.Tickets.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Tickets.Data;

internal sealed class EventParticipationRepository(IDbContextFactory<TicketsDbContext> factory)
    : SectionRepository<TicketsDbContext>(factory), IEventParticipationRepository
{
    public async Task<IReadOnlyList<EventParticipation>> GetByUserIdAsync(Guid userId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.EventParticipations.AsNoTracking().Where(ep => ep.UserId == userId).ToListAsync(ct), ct);

    public async Task<IReadOnlyList<EventParticipation>> GetAllAsync(CancellationToken ct = default) => await RunAsync(ctx => ctx.EventParticipations.AsNoTracking().ToListAsync(ct), ct);

    public async Task<bool> UpsertAsync(
        Guid userId, ParticipationEventKey key, ParticipationStatus status, ParticipationSource source,
        Instant? declaredAt, Instant? checkedInAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var existing = await OfEvent(ctx.EventParticipations, key)
            .FirstOrDefaultAsync(ep => ep.UserId == userId, ct);
        if (existing is null)
        {
            ctx.EventParticipations.Add(new EventParticipation
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Year = key.Year,
                EventSettingsId = key.EventSettingsId,
                Status = status,
                Source = source,
                DeclaredAt = declaredAt,
                CheckedInAt = checkedInAt,
            });
        }
        else
        {
            // Preserve attended metadata; a later real scan may fill a missing arrival.
            if (existing.Status == ParticipationStatus.Attended)
            {
                if (status != ParticipationStatus.Attended || existing.CheckedInAt is not null || checkedInAt is null)
                    return false;
            }
            else
            {
                existing.Status = status;
                existing.Source = source;
                existing.DeclaredAt = declaredAt;
            }
            existing.EventSettingsId = key.EventSettingsId;
            // Arrival is write-once, including when attendance was known before its timestamp.
            existing.CheckedInAt ??= checkedInAt;
        }

        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UndoCheckInAsync(Guid userId, ParticipationEventKey key, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var existing = await OfEvent(ctx.EventParticipations, key)
            .FirstOrDefaultAsync(ep => ep.UserId == userId, ct);
        if (existing is not { Status: ParticipationStatus.Attended })
            return false;

        existing.Status = ParticipationStatus.Ticketed;
        existing.Source = ParticipationSource.TicketSync;
        existing.DeclaredAt = null;
        existing.CheckedInAt = null;
        existing.EventSettingsId = key.EventSettingsId;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ClearAsync(
        Guid userId, ParticipationEventKey key, ParticipationSource requiredSource,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var existing = await OfEvent(ctx.EventParticipations, key)
            .FirstOrDefaultAsync(ep => ep.UserId == userId, ct);
        if (existing?.Status is null
            || existing.Source != requiredSource
            || existing.Status == ParticipationStatus.Attended)
        {
            return false;
        }

        ctx.EventParticipations.Remove(existing);

        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<(Guid UserId, ParticipationStatus Status)>> BackfillAsync(
        ParticipationEventKey key, IReadOnlyList<(Guid UserId, ParticipationStatus Status)> entries,
        CancellationToken ct = default)
    {
        if (entries.Count == 0)
            return [];

        await using var ctx = await CreateDbContextAsync(ct);
        var existing = await OfEvent(ctx.EventParticipations, key)
            .ToDictionaryAsync(ep => ep.UserId, ct);

        // Compare each touched record's final state with where it started, so a user listed twice
        // reports once with the status that was committed.
        var before = new Dictionary<Guid, (ParticipationStatus? Status, ParticipationSource Source, Instant? DeclaredAt)>();
        foreach (var (userId, status) in entries)
        {
            if (!existing.TryGetValue(userId, out var ep))
            {
                ep = new EventParticipation
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    Year = key.Year,
                    EventSettingsId = key.EventSettingsId,
                };
                ctx.EventParticipations.Add(ep);
                existing[userId] = ep;
            }
            ep.EventSettingsId = key.EventSettingsId;
            before.TryAdd(userId, (ep.Status, ep.Source, ep.DeclaredAt));

            if (ep.Status == ParticipationStatus.Attended)
                continue;

            ep.Status = status;
            ep.Source = ParticipationSource.AdminBackfill;
            ep.DeclaredAt = null;
        }

        var changed = before
            .Where(b => (existing[b.Key].Status, existing[b.Key].Source, existing[b.Key].DeclaredAt) != b.Value)
            .Select(b => (b.Key, existing[b.Key].Status!.Value))
            .ToList();
        await ctx.SaveChangesAsync(ct);
        return changed;
    }

    public async Task ReassignAsync(
        Guid sourceUserId, Guid targetUserId,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.EventParticipations
            .Where(ep => ep.UserId == sourceUserId || ep.UserId == targetUserId)
            .ToListAsync(ct);

        var sourceByEvent = rows.Where(ep => ep.UserId == sourceUserId).ToDictionary(EventOf);
        var targetByEvent = rows.Where(ep => ep.UserId == targetUserId).ToDictionary(EventOf);
        foreach (var (evt, sourceRow) in sourceByEvent)
        {
            if (sourceRow.Status is null)
            {
                ctx.EventParticipations.Remove(sourceRow);
                continue;
            }

            if (!targetByEvent.TryGetValue(evt, out var targetRow))
            {
                targetRow = new EventParticipation
                {
                    Id = Guid.NewGuid(),
                    UserId = targetUserId,
                    Year = sourceRow.Year,
                    EventSettingsId = sourceRow.EventSettingsId,
                };
                ctx.EventParticipations.Add(targetRow);
            }

            if (StatusPrecedence(sourceRow.Status) > StatusPrecedence(targetRow.Status))
            {
                targetRow.Status = sourceRow.Status;
                targetRow.Source = sourceRow.Source;
                targetRow.DeclaredAt = sourceRow.DeclaredAt;
            }
            targetRow.CheckedInAt ??= sourceRow.CheckedInAt;

            ctx.EventParticipations.Remove(sourceRow);
        }

        await ctx.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<int>> GetUnstampedYearsAsync(CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.EventParticipations.AsNoTracking()
            .Where(ep => ep.EventSettingsId == null)
            .Select(ep => ep.Year)
            .Distinct()
            .ToListAsync(ct), ct);

    public async Task<int> StampEventIdsAsync(IReadOnlyDictionary<int, Guid> eventByYear, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var years = eventByYear.Keys.ToList();
        var rows = await ctx.EventParticipations
            .Where(ep => ep.EventSettingsId == null && years.Contains(ep.Year))
            .ToListAsync(ct);
        foreach (var row in rows) row.EventSettingsId = eventByYear[row.Year];
        await ctx.SaveChangesAsync(ct);
        return rows.Count;
    }

    private static IQueryable<EventParticipation> OfEvent(
        IQueryable<EventParticipation> rows, ParticipationEventKey key) =>
        rows.Where(ep => ep.EventSettingsId == key.EventSettingsId
            || (key.OwnsUnstampedRows && ep.EventSettingsId == null && ep.Year == key.Year));

    /// <summary>A stamped row's event, else its year: the merge folds rows of the same event.</summary>
    private static (Guid? EventSettingsId, int Year) EventOf(EventParticipation ep) => (ep.EventSettingsId, ep.EventSettingsId is null ? ep.Year : 0);

    private static int StatusPrecedence(ParticipationStatus? status) =>
        status switch
        {
            ParticipationStatus.Attended => 4,
            ParticipationStatus.Ticketed => 3,
            ParticipationStatus.NoShow => 2,
            ParticipationStatus.NotAttending => 1,
            _ => 0
        };
}
