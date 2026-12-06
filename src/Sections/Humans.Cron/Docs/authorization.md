# Cron — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `CronController` | Class | `Board, Admin` to read; `RunNow` `Admin` | `PolicyNames.BoardOrAdmin` on the class, `PolicyNames.AdminOnly` on the POST |
| `CronTool` (MCP `cron`, `cron_job`) | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin`; Backdoor's MCP gate hides and refuses it for anyone else |

The POST carries `[ValidateAntiForgeryToken]`. No action opts out with `[AllowAnonymous]`.
