# Humans.Debug — Contracts

Empty on purpose.

`Contracts/` holds everything consumed from outside the section. Debug is a pure **consumer**:
it owns no tables and publishes no services, and nothing outside it names a Debug type. The controllers
compose over Base diagnostics singletons (`IClientStatsTracker`, `IHttpStatusTracker`,
`ConfigurationRegistry`, `QueryStatistics`, `ICacheStatsProvider`, `IEnumerable<ICacheStats>`,
`IAdminDatabaseDiagnosticsService`, `ISectionCatalog`), each registered by its own owner. `Section.Register` adds the internal `DataMigrationService`, which hosts every
section's `ISectionDataMigrations` and `ISectionHandovers` (Base seams, so no Debug type is named from outside), plus the audit-action contributor and the MCP `logs` tool.

What Debug contributes outward goes by *name*, not by type: `Section`'s `ISectionAdminNav` supplies the
one Debug sidebar group (controller/action names, on `PolicyNames.BoardOrAdmin`)
and its `ISectionChrome` supplies the `UserSetMembershipCard` view component to the admin dashboard's
chrome slot.

A folder rather than a `Humans.Debug.Contracts` project: folder vs. project is decided by
where the consumer lives, and there are no consumers at all.
