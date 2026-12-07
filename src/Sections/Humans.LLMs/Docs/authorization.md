# LLMs — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `LLMsController` | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` on the class |

`DefaultModel` (POST, family and effort) narrows to `PolicyNames.AdminOnly`. No action opts out with `[AllowAnonymous]`.
