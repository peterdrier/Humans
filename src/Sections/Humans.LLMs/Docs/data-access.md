# LLMs — Data Access

## LLMs

Folder: `src/Sections/Humans.LLMs/Services/`. **DbContext:** `LLMsDbContext`. `Repository`
(`src/Sections/Humans.LLMs/Data/Repository.cs`, implements `ILLMsRepository`) injects
`IDbContextFactory<LLMsDbContext>` directly. Owns `LLMCalls`.

### LLMsService (Scoped, implements `ILLMsService` and `ILLMsCallLogService`)

Repository: `ILLMsRepository`, called only by `LLMsService`.

| Table | R/W |
|-------|-----|
| LLMCalls | R/W (a row per streamed call; read for the dashboard and health check; pruned after 90 days) |

Cross-section calls: `ISettingsService` (the `LLMs:DefaultModel` and `LLMs:DefaultEffort` settings), `IAuditLogService` (default model changes).

### AnthropicClient (`Services/Anthropic/`, Singleton, implements internal `IAnthropicClient`)

Outbound API client over `AnthropicOptions`. No DB access, no cache.
