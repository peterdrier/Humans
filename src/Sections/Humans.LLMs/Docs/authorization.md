# LLMs — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `LLMsController` | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` on the class |

`DefaultModel` (POST, model and effort) narrows to `PolicyNames.AdminOnly`. No action opts out with `[AllowAnonymous]`.
