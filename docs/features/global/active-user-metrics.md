<!-- freshness:triggers
  src/Humans.Base/Interfaces/IUserActivityTracker.cs
  src/Humans.Web/Services/UserActivityTracker.cs
  src/Humans.Web/Middleware/UserActivityTrackingMiddleware.cs
  src/Humans.Web/Controllers/AdminController.cs
  src/Humans.Web/ViewComponents/AdminSummaryViewComponent.cs
-->
<!-- freshness:flag-on-change
  Window set (5m/1h/24h), in-memory-only guarantee, middleware pipeline position, and what gets dropped vs. what's a real signal — review when any of these change.
-->

# Active User Metrics

Admins need a count of distinct people using the app, including members whose existing sign-in cookie remains valid. LastSignInAt records sign-in, not ongoing activity.

## User Stories

### US-AUM.1: Admin sees "is anyone using this right now"
**As an** Admin
**I want** a tile on `/Admin` that shows how many distinct users have hit the site in the last 5 minutes / 1 hour / 24 hours
**So that** I can answer "is the site actually being used" without checking Coolify or grafana
**Acceptance:**
- `/Admin` (any AnyAdminRole policy holder) shows three tiles: Online now (5m), Active (1h), Active (24h)
- Tiles update on page load; no client-side polling
- Counts are distinct users, not request counts

### US-AUM.2: Prometheus scrapes the same numbers
**As an** operator (or future Grafana dashboard)
**I want** `humans.active_users{window="5m|1h|24h"}` exposed at `/metrics`
**So that** I can graph usage over time and alert on "nobody used the site in 24h"
**Acceptance:**
- `curl /metrics | grep humans_active_users` returns three series
- Series share the existing `Humans.Metrics` meter (no new exporter wiring)

### US-AUM.3: 403'd users still count
**As an** operator
**I want** authenticated users who hit an endpoint they're not authorized for (admin-only page as a non-admin) to count as "active"
**So that** the gauge reflects all signed-in traffic, not just authorized traffic
**Acceptance:**
- The middleware runs between `UseAuthentication` and `UseAuthorization` so authorization short-circuiting doesn't suppress the touch

## Functional contract

[Admin Shell: activity metrics](../../sections/admin-shell.md#activity-metrics) owns the trailing windows, process-local storage, middleware position and metric surface. The counts reset on restart and do not provide durable weekly or monthly usage analytics.
