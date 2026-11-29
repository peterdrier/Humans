using System.Data.Common;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Humans.Base.Hosting;

/// <summary>One row a <see cref="SqlCopy"/> statement changed, as the audit entry it becomes.</summary>
internal sealed record SqlCopyChange(
    AuditActionDefinition Action, string SubjectType, Guid SubjectId, string Description);

/// <summary>Runs a <see cref="SqlCopy"/>'s SQL on a section context's connection. All sections share one database.</summary>
internal static class SqlCopyRunner
{
    public static async Task<bool> HasPendingAsync(DbContext db, SqlCopy copy, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var command = db.Database.GetDbConnection().CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = copy.PendingSql;
                var reader = await command.ExecuteReaderAsync(ct);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(ct);
                }
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Runs every statement in one transaction: all of the copy lands, or none of it.</summary>
    public static async Task<IReadOnlyList<SqlCopyChange>> RunAsync(DbContext db, SqlCopy copy, CancellationToken ct)
    {
        var changes = new List<SqlCopyChange>();
        var transaction = await db.Database.BeginTransactionAsync(ct);
        await using (transaction.ConfigureAwait(false))
        {
            foreach (var statement in copy.Statements)
            {
                var command = db.Database.GetDbConnection().CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.Transaction = transaction.GetDbTransaction();
                    command.CommandText = statement;
                    var reader = await command.ExecuteReaderAsync(ct);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct))
                        {
                            changes.Add(ReadChange(copy, reader));
                        }
                    }
                }
            }

            await transaction.CommitAsync(ct);
        }

        return changes;
    }

    private static SqlCopyChange ReadChange(SqlCopy copy, DbDataReader reader)
    {
        var actionName = reader.GetString(reader.GetOrdinal("action"));
        var action = copy.Actions.FirstOrDefault(a => string.Equals(a.Name, actionName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"SQL copy {copy.Key} returned the audit action '{actionName}', which it does not declare.");
        return new SqlCopyChange(
            action,
            reader.GetString(reader.GetOrdinal("subject_type")),
            reader.GetGuid(reader.GetOrdinal("subject_id")),
            reader.GetString(reader.GetOrdinal("description")));
    }
}
