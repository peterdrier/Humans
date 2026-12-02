# Cron — Data Access

## Cron

Folder: `src/Sections/Humans.Cron/Services/`. **DbContext:** `CronDbContext`. `Repository`
(`src/Sections/Humans.Cron/Data/Repository.cs`, implements `ICronRepository`) injects
`IDbContextFactory<CronDbContext>` directly. Owns `CronRuns`.

### CronService (Scoped, implements `ICronService`)

Repository: `ICronRepository`, called only by `CronService`.

| Table | R/W |
|-------|-----|
| CronRuns | R/W (a row per run; finished, marked interrupted at start-up, pruned after 90 days) |

No cross-section service calls. Reads every section's `ISectionJobs` contribution and resolves the job types from DI.
