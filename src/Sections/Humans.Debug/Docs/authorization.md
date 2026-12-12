# Debug — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| Community on `/Admin` | View component | Board, Admin | `PolicyNames.BoardOrAdmin` before reading the cross-section cohorts. Email and Google activity additionally require Admin. |
| `DebugController` | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` |
| `DebugController` actions — `Logs`, `HttpErrors`, `Configuration`, `Database`, `DbStats`, `CacheStats`, `ClientStats`, `Timings`, `Sections` | Action | `Board, Admin` | `PolicyNames.BoardOrAdmin` (all inherit the class-level policy; read-only) |
| `DebugController.ResetDbStats` / `ResetCacheStats` | Action | `Admin` | `PolicyNames.AdminOnly` (the mutating POSTs) |
| `DebugController.DbVersion` | Action | `AllowAnonymous` | Override |
| `UsersDebugController` (`Index`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` (`/Debug/Users`) |
| `DataMigrationsController` (`Index`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` (`/Debug/DataMigrations`) |
| `DataMigrationsController.Apply` | Action | `Admin` | `PolicyNames.AdminOnly` (`[ValidateAntiForgeryToken]`) |
| `GET /api/data-migrations` (minimal API, `ISectionEndpoints`) | Endpoint | `AllowAnonymous` | Keys, pending counts and done flags only — never row data |
| `LogsTool` (MCP `logs`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin`; Backdoor's MCP gate hides and refuses it for anyone else |
