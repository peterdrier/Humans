# Under26 — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `Under26Controller` | Class | Any signed-in, active member | `[Authorize]`; the Shell's active-membership gate applies (no `[AllowBeforeActiveMembership]`) |
| `Under26Controller.Result` | Action | The member the Didit session was started for | Didit's `vendor_data` must equal the signed-in user; anyone else gets "not yours" and no grant |
