<!-- freshness:triggers
  src/Sections/Humans.Google/Services/GoogleGroupSyncService.cs
  src/Sections/Humans.Google/Contracts/IGoogleGroupSync.cs
  src/Sections/Humans.Google/Contracts/IGoogleGroupMembershipSource.cs
  src/Sections/Humans.Google/Services/IGoogleGroupSyncScheduler.cs
  src/Sections/Humans.Google/Services/Workspace/IGoogleGroupMembershipClient.cs
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Camps/Services/CampRoleService.cs
  src/Sections/Humans.Google/Services/HangfireGoogleGroupSyncScheduler.cs
  src/Sections/Humans.Teams/Services/SystemTeamSyncJob.cs
  src/Sections/Humans.Google/Controllers/GoogleController.cs
-->
<!-- freshness:flag-on-change
  Source/orchestrator split, ReconcileAll vs ReconcileOne semantics, fail-closed collision rule, capped scoped retries, and the hourly skip of refused adds. Review when the group sync service, source interfaces, or scheduler change.
-->

# Google Group Membership Sync

## Purpose

Google Group membership is reconciled as expected state from application-owned sources, not as per-user imperative add/remove calls. This keeps group ownership explicit, avoids coupling every membership owner to Google APIs, and lets Google failures retry independently of team/email writes.

## Architecture

`IGoogleGroupMembershipSource` is the plugin contract. A source claims one or more Google group keys and returns expected user IDs for each key. Sources do not hydrate emails, filter users, inspect Google, or mutate Google.

`GoogleGroupSyncService` implements `IGoogleGroupSync` and owns the shared orchestration:

- load all source claims
- detect duplicate group-key claims
- hydrate users, Google emails, and profiles
- filter deleted, merged, suspended, and signup-rejected users (a Drive-rejected address stays in)
- diff expected members against Google group members
- apply adds/removes according to Google Groups sync mode
- audit, notify on removals, and schedule scoped retries

`TeamService` directly implements `IGoogleGroupMembershipSource` for team Google Groups, Camps' `CampRoleService` implements it for camp role groups, and Workgroups' `WorkgroupGoogleGroupSource` for a workgroup's optional email group. `ITeamService` intentionally does not inherit the source interface; Teams registers the concrete service as a source so the Teams public service boundary does not grow for Google-only ownership.

## Reconciliation Modes

`ReconcileAllAsync` is the daily, hourly teams-system-sync, and bulk preview/execute path. It loads every source claim, hydrates expected users once for the pass, records per-group errors, and schedules the capped scoped retry path for groups that fail during Execute. A transport error (a reset connection) in the provisioning or membership client is that group's error, never the pass's.

`ReconcileOneAsync` is the scoped path used by per-row Execute and queued Hangfire requests after team membership or Google-email changes. On Google API failure during Execute, it schedules delayed retries for the same group key, capped at five scoped retry attempts.

Provisioning and each membership mutation finish their required follow-through independently of job cancellation: creation includes settings, audit, follow-up lookup and failure/retry records; member changes include sync logs, failure/retry records, rejected-address status and successful-removal notification. Initial reads keep the caller token, which is checked before starting each next group or member. A completed group finishes its synced-status write even if shutdown followed its final mutation.

## Collision Rule

Group-key collisions are fail-closed. If more than one source claims the same key, the orchestrator logs and audits the collision and skips mutation for that group. First-wins is forbidden because it could silently remove members claimed by another owner.

## Triggers

Team membership and Google-email changes enqueue scoped group reconciliation after the application write commits. Drive permissions still use the Google sync outbox and `IGoogleSyncWrite`; group membership uses `IGoogleGroupSync`.

When Google rejects a target member email specifically, the refusal is logged to the sync log and the warning log includes the email address; no retry is scheduled. The hourly system-team run skips an address whose latest add to that group was refused; every other sync of the group tries it again. Group sync never writes or reads the Workspace identity status: that mark is Drive's. Generic Google API failures such as billing, quota, and backend errors do not mutate user email state; they leave the group sync eligible for the capped scoped retry path.
