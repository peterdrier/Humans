<!-- freshness:triggers
  src/Humans.Base/Interfaces/IClientStatsTracker.cs
  src/Humans.Web/Services/ClientStatsTracker.cs
  src/Humans.Web/Middleware/ClientStatsMiddleware.cs
  src/Humans.Web/Program.cs
  src/Humans.Web/Services/UserAgentClassifier.cs
  src/Sections/Humans.Debug/**
-->
<!-- freshness:flag-on-change
  The >399 capture predicate, the 499-for-aborted convention, the re-execute
  skip (status-code pages) and re-execute record (exception handler), the 429
  OnRejected hook, buffer capacity / truncation bounds, and the
  in-memory/reset-on-restart guarantee — review when any of these change.
-->

# HTTP Errors (Debug)

Response-code totals alone cannot distinguish bot probes from broken links or member problems. This screen adds recent request detail; [Debug.md](../Debug.md#telemetry) owns capture, buffering, privacy and access rules.

## User Stories

### US-HE.1: Attribute error traffic

As a Board member or Admin investigating an error spike, I want to inspect recent requests by time, status, method, URL, IP, authenticated user and client label. I can filter by status and compare the retained requests with lifetime totals, then use that evidence to distinguish scraping from a member-facing failure.

The screen is reachable from the Debug navigation and the [Client Stats](client-stats.md) status panel.
