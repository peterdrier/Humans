# Cron — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `CronController` | Class | `Board, Admin` to read; `RunNow` `Admin` | `PolicyNames.BoardOrAdmin` on the class, `PolicyNames.AdminOnly` on the POST |

The POST carries `[ValidateAntiForgeryToken]`. No action opts out with `[AllowAnonymous]`.
