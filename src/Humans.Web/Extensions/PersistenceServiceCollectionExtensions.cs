using Humans.Base.Hosting;
using Humans.Web.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Humans.Web.Extensions;

/// <summary>Shell's persistence wiring. Users registers the Identity stores.</summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers Shell's Data Protection context and the migration runner for all registered contexts.
    /// Register the Npgsql data source and any interceptors first.
    /// </summary>
    public static IServiceCollection AddHumansPersistence(this IServiceCollection services)
    {
        // Migrated by DatabaseMigrationHostedService alongside every section's context.
        services.AddSectionDbContext<SystemDbContext>(sentinelTable: "DataProtectionKeys");

        services.AddHostedService<DatabaseMigrationHostedService>();

        return services;
    }

    /// <summary>
    /// Keeps the diagnostics repository inside Shell. Consumers use
    /// <see cref="Humans.Base.Interfaces.Admin.IAdminDatabaseDiagnosticsService"/>.
    /// </summary>
    public static IServiceCollection AddAdminDatabaseDiagnostics(this IServiceCollection services)
    {
        services.AddSingleton<Repositories.Admin.IAdminDatabaseDiagnosticsRepository,
            Repositories.Admin.AdminDatabaseDiagnosticsRepository>();
        services.AddScoped<Base.Interfaces.Admin.IAdminDatabaseDiagnosticsService,
            Services.AdminDatabaseDiagnosticsService>();
        return services;
    }

    public static IDataProtectionBuilder PersistKeysToSystemDbContext(this IDataProtectionBuilder builder) =>
        builder.PersistKeysToDbContext<SystemDbContext>();
}
