# Debug — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `DebugController` | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` |
| `DebugController` actions — `Logs`, `HttpErrors`, `Configuration`, `Database`, `DbStats`, `CacheStats`, `ClientStats`, `Timings`, `Sections`, `FormatGallery`, `Translations` | Action | `Board, Admin` | `PolicyNames.BoardOrAdmin` (all inherit the class-level policy; read-only) |
| `DebugController.ResetDbStats` / `ResetCacheStats` | Action | `Admin` | `PolicyNames.AdminOnly` (the mutating POSTs) |
| `DebugController.DbVersion` | Action | `AllowAnonymous` | Override |
| `UsersDebugController` (`Index`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` (`/Debug/Users`) |
| `DataMigrationsController` (`Index`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` (`/Debug/DataMigrations`) |
| `DataMigrationsController.Apply` | Action | `Admin` | `PolicyNames.AdminOnly` (`[ValidateAntiForgeryToken]`) |
| `GET /api/data-migrations` (minimal API, `ISectionEndpoints`) | Endpoint | `AllowAnonymous` | Keys, pending counts and done flags only — never row data |
| `LogsTool` (MCP `logs`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin`; Backdoor's MCP gate hides and refuses it for anyone else |
| `WidgetGalleryController.ApproveTableDemoRow` | Action | `Admin` | `PolicyNames.AdminOnly` (the table-demo POST) |
| `ColorPaletteController` | Class | `AllowAnonymous` | — (design reference page: palette, controls, typography; linked from the admin sidebar "Debug" group) |
| `WidgetGalleryController` | Class | `Board`, `Admin` | `PolicyNames.BoardOrAdmin` (Board-or-Admin catalog of reusable UI widgets; companion to `/ColorPalette`) |
| `ScreenRulesController` | Class | `Admin` | `PolicyNames.AdminOnly` (`/Debug/ScreenRules`, the screen rules guide; Board does not see it) |
