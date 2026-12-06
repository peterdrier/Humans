using Humans.Base.Data;
using Humans.Base.Extensions;
using Humans.Google.Contracts;
using Humans.Google.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Google.Data;

internal sealed class GoogleResourceRepository(IDbContextFactory<GoogleIntegrationDbContext> factory) : SectionRepository<GoogleIntegrationDbContext>(factory), IGoogleResourceRepository
{
    public async Task<IReadOnlySet<string>> GetRejectedDriveIdsAsync(CancellationToken ct = default) =>
        await RunAsync(async ctx => (await ctx.DriveSyncRejections.AsNoTracking()
            .Select(r => r.FolderId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal), ct);

    public async Task RejectDriveResourceAsync(string folderId, Instant rejectedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.DriveSyncRejections.FindAsync([folderId], ct);
        if (row is null)
            ctx.DriveSyncRejections.Add(new DriveSyncRejection { FolderId = folderId, RejectedAt = rejectedAt });
        else
            row.RejectedAt = rejectedAt;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task<bool> ClearDriveRejectionAsync(string folderId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.DriveSyncRejections.FindAsync([folderId], ct);
        if (row is null) return false;
        ctx.DriveSyncRejections.Remove(row);
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<TeamGoogleResource?> GetByIdAsync(Guid resourceId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == resourceId, ct), ct);

    public async Task<IReadOnlyList<TeamGoogleResource>> GetActiveByTeamIdAsync(Guid teamId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .Where(r => r.TeamId == teamId && r.IsActive)
            .ToListAsync(ct), ct);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TeamGoogleResource>>> GetActiveByTeamIdsAsync(
        IReadOnlyCollection<Guid> teamIds,
        CancellationToken ct = default)
    {
        if (teamIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<TeamGoogleResource>>();
        }

        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.GoogleResources
            .AsNoTracking()
            .Where(r => teamIds.Contains(r.TeamId) && r.IsActive)
            .ToListAsync(ct);

        var result = new Dictionary<Guid, IReadOnlyList<TeamGoogleResource>>(teamIds.Count);
        foreach (var teamId in teamIds)
        {
            result[teamId] = [];
        }
        foreach (var group in rows.GroupBy(r => r.TeamId))
        {
            result[group.Key] = group.ToList();
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetNamesByIdsAsync(
        IReadOnlyCollection<Guid> resourceIds,
        CancellationToken ct = default)
    {
        if (resourceIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        await using var ctx = await CreateDbContextAsync(ct);
        return await ctx.GoogleResources
            .AsNoTracking()
            .Where(r => resourceIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Name })
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetActiveResourceCountsByTeamAsync(CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .Where(r => r.IsActive)
            .GroupBy(r => r.TeamId)
            .Select(g => new { TeamId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TeamId, x => x.Count, ct), ct);

    public async Task<IReadOnlyList<TeamGoogleResource>> GetActiveByResourceTypeAsync(
        GoogleResourceType resourceType,
        CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .Where(r => r.IsActive && r.ResourceType == resourceType)
            .ToListAsync(ct), ct);

    public async Task<int> GetCountAsync(CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources.AsNoTracking().CountAsync(ct), ct);

    public async Task<TeamGoogleResource?> FindActiveByGoogleIdAsync(
        Guid teamId,
        string googleId,
        GoogleResourceType type,
        CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.TeamId == teamId
                && r.GoogleId == googleId
                && r.ResourceType == type
                && r.IsActive, ct), ct);

    public async Task<TeamGoogleResource?> FindInactiveByGoogleIdAsync(
        Guid teamId,
        string googleId,
        GoogleResourceType type,
        CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.GoogleResources
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.TeamId == teamId
                && r.GoogleId == googleId
                && r.ResourceType == type
                && !r.IsActive, ct), ct);

    public async Task<TeamGoogleResource?> FindActiveGroupByEmailAsync(
        Guid teamId,
        string normalizedGroupEmail,
        CancellationToken ct = default)
    {
        return (await GetActiveByTeamIdAsync(teamId, ct)).FirstOrDefault(r =>
            r.ResourceType == GoogleResourceType.Group
            && string.Equals(r.GoogleId, normalizedGroupEmail, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<TeamGoogleResource?> FindInactiveGroupByCandidatesAsync(
        Guid teamId,
        string googleNumericId,
        string normalizedGroupEmail,
        string? normalizedGroupUrl = null,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var groups = await ctx.GoogleResources
            .AsNoTracking()
            .Where(r => r.TeamId == teamId
                && r.ResourceType == GoogleResourceType.Group
                && !r.IsActive)
            .ToListAsync(ct);
        return groups.FirstOrDefault(r => string.Equals(r.GoogleId, googleNumericId, StringComparison.Ordinal)
            || string.Equals(r.GoogleId, normalizedGroupEmail, StringComparison.OrdinalIgnoreCase)
            || (normalizedGroupUrl is not null && string.Equals(r.Url, normalizedGroupUrl, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task AddAsync(TeamGoogleResource resource, CancellationToken ct = default) =>
        await InsertAsync(resource, ct);

    public async Task<TeamGoogleResource?> ReactivateAsync(
        Guid resourceId,
        string name,
        string? url,
        Instant lastSyncedAt,
        string? newGoogleId,
        DrivePermissionLevel? newPermissionLevel,
        Guid? deactivateResourceId = null,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FirstOrDefaultAsync(r => r.Id == resourceId, ct);
        if (row is null)
        {
            return null;
        }

        if (deactivateResourceId is { } previousId && previousId != resourceId)
        {
            var previous = await ctx.GoogleResources.FirstOrDefaultAsync(
                r => r.Id == previousId && r.TeamId == row.TeamId && r.ResourceType == row.ResourceType, ct);
            if (previous is not null)
                previous.IsActive = false;
        }

        if (newGoogleId is not null)
        {
            row.GoogleId = newGoogleId;
        }
        row.Name = name;
        row.Url = url;
        row.LastSyncedAt = lastSyncedAt;
        row.IsActive = true;
        row.ErrorMessage = null;
        if (newPermissionLevel is { } level)
        {
            row.DrivePermissionLevel = level;
        }

        await ctx.SaveChangesAsync(ct);
        return row;
    }

    public async Task UnlinkAsync(Guid resourceId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FirstOrDefaultAsync(r => r.Id == resourceId, ct);
        if (row is null)
        {
            return;
        }

        row.IsActive = false;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task<bool> UpdatePermissionLevelAsync(
        Guid resourceId,
        DrivePermissionLevel level,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FindAsync([resourceId], ct);
        if (row is null)
        {
            return false;
        }

        row.DrivePermissionLevel = level;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<TeamGoogleResource?> SetRestrictInheritedAccessAsync(
        Guid resourceId,
        bool restrict,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FindAsync([resourceId], ct);
        if (row is null)
        {
            return null;
        }

        row.RestrictInheritedAccess = restrict;
        await ctx.SaveChangesAsync(ct);
        return row;
    }

    public async Task<IReadOnlyList<TeamGoogleResource>> DeactivateByTeamAsync(
        Guid teamId,
        GoogleResourceType? resourceType,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var query = ctx.GoogleResources.Where(r => r.TeamId == teamId && r.IsActive);
        if (resourceType is { } rt)
        {
            query = query.Where(r => r.ResourceType == rt);
        }

        var rows = await query.ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        foreach (var row in rows)
        {
            row.IsActive = false;
        }
        await ctx.SaveChangesAsync(ct);
        return rows;
    }

    public async Task MarkSyncedAsync(Guid resourceId, Instant now, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FindAsync([resourceId], ct);
        if (row is null)
        {
            return;
        }

        row.LastSyncedAt = now;
        row.ErrorMessage = null;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task MarkSyncedManyAsync(
        IReadOnlyCollection<Guid> resourceIds,
        Instant now,
        CancellationToken ct = default)
    {
        if (resourceIds.Count == 0)
        {
            return;
        }

        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.GoogleResources
            .Where(r => resourceIds.Contains(r.Id))
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            row.LastSyncedAt = now;
            row.ErrorMessage = null;
        }
        await ctx.SaveChangesAsync(ct);
    }

    public async Task SetErrorMessageManyAsync(
        IReadOnlyCollection<Guid> resourceIds,
        string errorMessage,
        CancellationToken ct = default)
    {
        if (resourceIds.Count == 0)
        {
            return;
        }

        await using var ctx = await CreateDbContextAsync(ct);
        var rows = await ctx.GoogleResources
            .Where(r => resourceIds.Contains(r.Id))
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            return;
        }

        errorMessage = errorMessage.Truncate(2000);

        foreach (var row in rows)
        {
            row.ErrorMessage = errorMessage;
        }
        await ctx.SaveChangesAsync(ct);
    }

    public async Task UpdateNameAsync(Guid resourceId, string name, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FindAsync([resourceId], ct);
        if (row is null)
        {
            return;
        }

        row.Name = name;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task DeactivateAsync(Guid resourceId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var row = await ctx.GoogleResources.FindAsync([resourceId], ct);
        if (row is null)
        {
            return;
        }

        row.IsActive = false;
        await ctx.SaveChangesAsync(ct);
    }
}
