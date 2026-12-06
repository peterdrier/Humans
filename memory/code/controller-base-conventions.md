---
name: Controllers inherit shared bases for user resolution and TempData messaging
description: MVC controllers extend `HumansControllerBase`; API controllers extend `ApiControllerBase` — never direct `_userManager.GetUserAsync` or `TempData[...]` calls.
---

Controllers that resolve the current human or set TempData messages must use the shared base classes instead of duplicating those patterns. The base is split by controller flavor so an API controller doesn't drag in view-rendering / TempData machinery it never uses.

**Rule:**
- MVC controllers (return views, use TempData, server-rendered pages) → inherit from `HumansControllerBase` (defined in `src/Humans.Base/Controllers/HumansControllerBase.cs`). Extends `Controller`.
- JSON API controllers (return `IActionResult` / `ActionResult<T>`, `[ApiController]` attribute, `/api/...` routes) → inherit from `ApiControllerBase` (defined in `src/Humans.Base/Controllers/ApiControllerBase.cs`). Extends `ControllerBase`. Intentional separation so API controllers stay slim and the LLM signal "this is an API controller" is loud.
- Use shared helpers:
  - Both bases: `GetCurrentUserId()` for the signed-in user (no lookup: once logged in, the user is the user; a merged or deleted account never reaches an ordinary action), `GetCurrentUserInfoAsync()` only when the action needs the record's fields (name, email, profile), `FindUserInfoByIdAsync(userId)`.
  - `HumansControllerBase`: `SetSuccess`/`SetError`/`SetInfo` (TempData PRG messaging).
- Do not write new direct `_userManager.GetUserAsync(User)` calls in either kind of controller when a base helper covers the case.
- Do not write direct `TempData["SuccessMessage"]`, `TempData["ErrorMessage"]`, or `TempData["InfoMessage"]` assignments in controllers.
- Do not extend bare `ControllerBase` or bare `Controller` in new controllers — pick the right shared base.

**Why:** Keeps PRG messaging and current-user reads consistent across controllers. The MVC/API split prevents an API controller from accidentally being treated as a view-returning page (and the LLM mistake of recommending TempData helpers on an API controller).
