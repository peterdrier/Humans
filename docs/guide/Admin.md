<!-- freshness:triggers
  src/Humans.Web/Views/Admin/**
  src/Humans.Web/Views/Shared/_AdminLayout.cshtml
  src/Humans.Web/ViewComponents/AdminSidebarViewComponent.cs
  src/Humans.Base/ViewComponents/AdminNavComposition.cs
  src/Sections/Humans.Users/Views/UsersAdmin/AdminList.cshtml
  src/Sections/Humans.Users/Views/UsersAdmin/AdminDetail.cshtml
  src/Sections/Humans.Users/Views/UsersAdminAccountMerges/**
  src/Sections/Humans.Notifications/Views/**
  src/Humans.Web/Controllers/AdminController.cs
  src/Sections/Humans.Users/Controllers/UsersAdminAccountMergesController.cs
  src/Sections/Humans.Users/Controllers/UsersAdminController.cs
  src/Sections/Humans.Consent/Controllers/AdminLegalDocumentsController.cs
  src/Sections/Humans.Notifications/Controllers/NotificationsController.cs
  src/Sections/Humans.Audit/Services/**
  src/Sections/Humans.Notifications/Services/**
  src/Sections/Humans.Users/Services/AccountMergeService.cs
  src/Sections/Humans.Users/Services/DuplicateAccountService.cs
  src/Sections/Humans.Auth/Services/SystemRoleService.cs
  src/Sections/Humans.Users/Services/AccountProvisioningService.cs
  src/Sections/Humans.Google/Services/SyncSettingsService.cs
-->
<!-- freshness:flag-on-change
  Global control panel — humans list, audit log, notifications, sync settings, duplicate/merge resolution, and admin diagnostics. Review when admin views, role-management surface, or sync-mode plumbing changes.
-->

# Admin

## What this section is for

The Admin section is the global control panel: managing humans (suspending, rejecting, assigning roles, purging in non-production), configuring Google sync, reading the audit log, triaging the notification inbox, and running technical operations like configuration review, in-memory logs, database version, cache and query stats, and Hangfire lock cleanup.

Admin is layered. **UsersAdmin** does human management — the list, detail, role assignments, suspend/unsuspend, reject, and workspace-account provisioning. **Board** reads the same list and detail pages but changes nothing there. **Admin** is the superset and additionally owns technical operations, sync settings, and duplicate-account resolution; Board can open the technical pages read-only. Domain admins like Teams Admin, Camps Admin, and Tickets Admin are separate roles covered in their own section guides.

![TODO: screenshot — Admin dashboard home showing the stat tile strip and sync status]

## Key pages at a glance

- `/Admin` — the admin dashboard: stat tiles contributed by each section (users, teams, shift coverage, audit entries, emails, store orders, expense reports, and more) plus live online-now/active-in-the-last-hour/24h counts, wrapped in the admin shell, with a left sidebar listing one row per section, A to Z (Audit, Barrios, Budget, Debug, Events, Google, Governance, Issues, Onboarding, Shifts, Store, Tickets, Users and more); the top bar names the section you are in and its pages show as tabs. Reachable by any admin-shaped role; each tile and sidebar item appears only if you're authorized for it.
- `/Users/Admin` — humans list (Board, UsersAdmin, Admin); filter by `UserState` with values like `?filter=bare`, `?filter=active`, `?filter=suspended`, `?filter=rejected`, and `?filter=deleting`.
- `/Users/Admin/{id}` — per-human detail, with suspend, unsuspend, reject, add role, and end role.
- `/Email/Admin/{id}/Outbox` — per-human email outbox.
- `/Audit` — global audit log, filterable and paginated.
- `/Notifications` — your notification inbox.
- `/Settings#google-sync` — per-service sync mode (Admin only), a tab on the Settings page.
- `/Debug/Configuration`, `/Debug/Logs`, `/Debug/HttpErrors`, `/Debug/Database`, `/Debug/DbStats`, `/Debug/CacheStats`, `/Debug/DbVersion` — technical diagnostics.
- `/Debug/Maintenance/ClearHangfireLocks` — clear stuck job locks (Admin only; requires restart).
- `/Users/Admin/AccountMerges` — the unified duplicate-detection + merge-request queue.
- `/Users/Admin/{id}/Purge` — permanent delete, disabled in production.
- `/hangfire` — Hangfire dashboard; Board can look, only Admin can act.

## As a Volunteer

Admin pages are not visible to you.

## As a Coordinator

The Coordinator role does not include global admin access; the domain-specific admin roles (Teams Admin, Camps Admin, Tickets Admin, Finance Admin, and so on) are separate and covered in their respective section guides.

## As a Board member / Admin

### Work the dashboard

Open `/Admin` for the dashboard. The stat tiles — users, teams, shift coverage, audit entries, and more, plus live online-now / active-1h / active-24h counts — give you a fast read on what's going on. Each tile is contributed by its own section and only shows if you're authorized for it. The left sidebar lists every section you have an admin tool in, alphabetically; pick one and its pages appear as tabs. What you see is scoped to your roles: an Admin sees everything; a Board member sees most sections, read-only apart from the Board's own decisions; a domain admin sees just their own area.

### Manage humans

Open `/Users/Admin`. Search by name or email, filter by `UserState` (`bare`, `active`, `suspended`, `rejected`, `deleting`, `merged`, or `deleted`) or by sync state (`googlerejected` — humans whose Google Workspace email has been permanently rejected by the sync), and click through to a human's detail page. From there you can:

- **Reject** a signup. Audited, and the human is notified. (There is no "approve volunteer" action — app access is automatic once the human enters their legal name (`UserState == Active`); Volunteers-team / Google Workspace provisioning follows from name + consents via the scheduled sync.)
- **Suspend** or **Unsuspend**. Suspension requires a note; it revokes Google Workspace access on the next sync and ends current memberships. Unsuspension clears the flag and re-queues access.
- **Add role** or **End role**. Role assignments are temporal — valid-from plus optional valid-to — and every change is audited. **Admin** can assign any role. **UsersAdmin** can assign any role **except** Admin. Board sees the roster but assigns nothing. The first Admin must be seeded directly in the database.

Suspend, unsuspend, reject, and role changes are for UsersAdmin and Admin; Board sees the page without those buttons. Every human-admin action writes an audit entry with your user as the actor.

### Read the audit log

`/Audit` shows every audit entry — role changes, suspensions, team join decisions, Google sync events, tier application decisions, anomalous Drive permission changes, workspace-account lifecycle, and more. Filter buttons scope to Anomalous Permissions, Access Granted/Revoked, Suspensions, and Roles. The log is **append-only** — database triggers prevent update and delete — except for entries marked **temporary**, which are deleted once older than the retention period set on `/Settings#retention`; `/Audit/Actions` lists which actions are kept forever and which are temporary. Deleted humans show as "Deleted User" rather than disappearing from the trail. Per-human and per-resource audit views are also linked from the human and resource detail pages.

### Triage the notification inbox

`/Notifications` is your shared "what needs my attention" view. Actionable notifications targeted at you personally appear under **Needs your attention**; work-queue counts (consent reviews pending, applications awaiting your vote, failed Google sync events, and similar) appear as **Work queues** meters below. When a group notification targets all Admins or all Coordinators of a team, **any recipient can resolve it for all** — the resolver's name is shown so no one duplicates work. Informational notifications (team changes, workspace credentials ready, drift fixes) fall under **Informational** (**Recent** in the bell popup). Each row and meter says who it is for ("For the Board", "For Consent Admins"). Opening an item marks it read and takes it off the bell. The bell icon shows a red count for unread actionable items and a green dot for informational-only.

### Configure Google sync

The **Google sync** tab of `/Settings#google-sync` (Admin only) sets each Google service to **None**, **AddOnly**, or **AddAndRemove**. **None** is a fast kill switch — no redeploy — that turns off both the scheduled jobs (hourly team sync, daily 03:00 reconciliation) and manual Sync Now for that service.

The sync outbox (`/Google/SyncOutbox`) shows pending and failed events. From there you can **Requeue** a single failed event or **Requeue All Failed** to retry all permanently-failed events in bulk; both actions are audited. On a human's admin detail page (`/Users/Admin/{id}`), **Re-run Google Sync** enqueues sync events for all of that human's teams (Admin only, also audited).

See [Google](Google.md) for the full Google surface.

### Run technical operations

Board can open these pages and read them; every action on them is **Admin only**.

- **Configuration** (`/Debug/Configuration`) lists every auto-discovered setting, classified as critical, recommended, or optional, with sensitive values masked.
- **API keys** (`/Backdoor`) allocates, rotates and revokes the personal keys that open the `/api/backdoor/*` machine APIs — the log, agent-transcript, issue and survey surfaces. A key goes to one human, authenticates as them, reaches only what they can reach, and is shown in plaintext exactly once. Anyone a Backdoor scope admits makes their own keys there (today that is Admin and Board); keys below Admin and Board expire after 30 days. Board sees every key; only Admin allocates, rotates and revokes someone else's.
- **Logs** (`/Debug/Logs`) shows recent in-memory Serilog entries for quick triage without shelling in.
- **HTTP errors** (`/Debug/HttpErrors`) shows recent HTTP error responses for quick diagnosis.
- **Database** (`/Debug/Database`) shows the database server's version, size, connections and settings, plus per-table row counts, sizes and activity and per-index size and scans.
- **DbStats**, **CacheStats**, **DbVersion** report query statistics, cache hit/miss rates, and applied and pending EF migrations.
- **ClearHangfireLocks** removes stuck background-job locks; the app must be restarted afterwards to re-register recurring jobs.
- **Hangfire dashboard** (`/hangfire`) opens for Board and Admin; only Admin can re-queue or otherwise change jobs.

### Resolve duplicate accounts

People merge their own accounts: adding an address that another account has confirmed mails a link, and confirming it while signed in merges the two. `/Users/Admin/AccountMerges` is for the rest. It lists auto-detected duplicate pairs (humans whose email addresses overlap across `User.Email` and `UserEmail.Email`, with Gmail / Googlemail equivalence) and lets you pick any two accounts by hand. For a pair you pick the survivor and merge; merging tombstones the archived account, re-FKs its data to the survivor, and consolidates all associated data onto the surviving account. **Recently merged** at the bottom shows every merge, self-service or by hand; a merge that stopped part-way is finished by merging the same two accounts again.

### Purge (non-production only)

`/Users/Admin/{id}/Purge` permanently deletes a human and all associated data, severing the OAuth link so the next Google login creates a fresh account. Purge is **disabled in production**, and you cannot purge your own account.

## Related sections

- [Profiles](Profiles.md) — the humans list and per-human detail page are the Profiles admin surface.
- [Teams](Teams.md) — Teams Admin and Coordinator duties live here; system team sync is triggered from the Google overview page (`/Google`).
- [Google](Google.md) — sync settings, workspace accounts, and sync audit views.
- [Governance](Governance.md) — role assignments (Admin, Board, UsersAdmin, Coordinator roles) and tier application vote finalization.
