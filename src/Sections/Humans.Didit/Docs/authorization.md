# Didit — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `DiditFakeController` | Class | Any signed-in member, own session only | `[Authorize]`; 404 unless the fake runs and the session is theirs |
