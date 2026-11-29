using System.Data.Common;
using System.Globalization;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Base.Hosting;

/// <summary>One row a <see cref="SqlCopy"/> statement changed, as the audit entry it becomes.</summary>
internal sealed record SqlCopyChange(
    AuditActionDefinition Action, string SubjectType, Guid SubjectId, string Description,
    string? TargetType, Guid? TargetId);

/// <summary>Runs a <see cref="SqlCopy"/>'s SQL on a section context's connection. All sections share one database.</summary>
internal static class SqlCopyRunner
{
    public static async Task<bool> HasPendingAsync(DbContext db, SqlCopy copy, CancellationToken ct) =>
        (await ReadPendingAsync(db, copy, firstRowOnly: true, ct)).Pending > 0;

    /// <summary>Every pending row, for the data migrations page.</summary>
    public static Task<DataMigrationStatus> ReadPendingAsync(
        IServiceProvider services, SqlCopy copy, CancellationToken ct) =>
        ReadPendingAsync(DatabaseOf(services), copy, firstRowOnly: false, ct);

    /// <summary>The button: the copy for the acting admin, one audit entry per changed row, then the section's reload.</summary>
    public static async Task<int> ApplyAsync(
        IServiceProvider services, SqlCopy copy, Guid actorUserId, CancellationToken ct)
    {
        var changes = await RunAsync(DatabaseOf(services), copy, ct);
        var audit = services.GetRequiredService<IAuditLogService>();
        foreach (var change in changes)
        {
            await audit.LogAsync(
                change.Action, change.SubjectType, change.SubjectId, change.Description, actorUserId,
                change.TargetId, change.TargetType);
        }

        if (copy.Reload is not null)
        {
            await copy.Reload(services, ct);
        }

        return changes.Count;
    }

    private static DbContext DatabaseOf(IServiceProvider services) =>
        (DbContext)services.GetRequiredService(
            services.GetServices<SectionDbContextRegistration>().First().ContextType);

    private static async Task<DataMigrationStatus> ReadPendingAsync(
        DbContext db, SqlCopy copy, bool firstRowOnly, CancellationToken ct)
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
                    var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
                    var rows = new List<IReadOnlyList<string>>();
                    while ((rows.Count == 0 || !firstRowOnly) && await reader.ReadAsync(ct))
                    {
                        rows.Add([.. columns.Select((_, column) => reader.IsDBNull(column)
                            ? ""
                            : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture) ?? "")]);
                    }

                    return new DataMigrationStatus(columns, rows);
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
            reader.GetString(reader.GetOrdinal("description")),
            Optional(reader, "target_type") is { } type ? reader.GetString(type) : null,
            Optional(reader, "target_id") is { } id ? reader.GetGuid(id) : null);
    }

    /// <summary>The column's position when the statement returns it with a value, else null.</summary>
    private static int? Optional(DbDataReader reader, string column)
    {
        for (var i = 0; i < reader.FieldCount; i++)
        {
            if (string.Equals(reader.GetName(i), column, StringComparison.Ordinal))
                return reader.IsDBNull(i) ? null : i;
        }

        return null;
    }
}
