using Humans.Base.Data;
using Humans.Roles.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Humans.Roles.Data;

internal sealed class RoleRepository(
    IDbContextFactory<RolesDbContext> factory,
    ILogger<RoleRepository> logger) : SectionRepository<RolesDbContext>(factory), IRoleRepository
{
    public async Task<IReadOnlyList<Role>> GetAllAsync(CancellationToken ct = default) =>
        await RunAsync(db => db.Roles.AsNoTracking().Include(r => r.Assignments).ToListAsync(ct), ct);

    public async Task AddAsync(Role role, CancellationToken ct = default) =>
        await InsertAsync(role, ct);

    public async Task UpdateAsync(Role role, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        db.Entry(role).State = EntityState.Modified;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> SaveWithAssignmentsAsync(
        Role role, bool isNew, IReadOnlyList<RoleAssignment> added, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        if (isNew)
            db.Roles.Add(role);
        else
            db.Entry(role).State = EntityState.Modified;
        db.RoleAssignments.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            logger.LogWarning("Saving role {RoleId} hit unique constraint {Constraint}: {Reason}", role.Id, pg.ConstraintName, pg.MessageText);
            return false;
        }
    }

    public async Task<bool> DeleteAsync(Guid roleId, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        return await db.Roles.Where(r => r.Id == roleId).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<bool> AddAssignmentAsync(RoleAssignment assignment, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        db.RoleAssignments.Add(assignment);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            logger.LogWarning("Assigning user {UserId} to role {RoleId} hit unique constraint {Constraint}: {Reason}",
                assignment.UserId, assignment.RoleId, pg.ConstraintName, pg.MessageText);
            return false;
        }
    }

    public async Task<bool> RemoveAssignmentAsync(Guid roleId, Guid userId, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        return await db.RoleAssignments
            .Where(a => a.RoleId == roleId && a.UserId == userId)
            .ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<IReadOnlyList<Guid>> RemoveAssignmentsAsync(
        Guid userId, IReadOnlyCollection<Guid>? roleIds, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        var rows = await db.RoleAssignments
            .Where(a => a.UserId == userId && (roleIds == null || roleIds.Contains(a.RoleId)))
            .ToListAsync(ct);
        db.RoleAssignments.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Select(a => a.RoleId).ToList();
    }

    public async Task<int> ReassignUserAsync(Guid fromUserId, Guid toUserId, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        var rows = await db.RoleAssignments.Where(a => a.UserId == fromUserId).ToListAsync(ct);
        if (rows.Count == 0)
            return 0;

        var survivorRoleIds = await db.RoleAssignments
            .Where(a => a.UserId == toUserId)
            .Select(a => a.RoleId)
            .ToListAsync(ct);

        foreach (var row in rows)
        {
            if (survivorRoleIds.Contains(row.RoleId))
                db.RoleAssignments.Remove(row);
            else
                row.UserId = toUserId;
        }

        await db.SaveChangesAsync(ct);
        return rows.Count(r => r.UserId == toUserId);
    }
}
