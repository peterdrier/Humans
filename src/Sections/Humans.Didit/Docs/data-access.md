<!-- freshness:triggers
  src/Sections/Humans.Didit/**
-->

# Didit — Data Access

### DiditService

`DiditClient` starts sessions and reads decisions via the external API. `FakeDiditService` implements the same `IDiditService` contract on an unconfigured non-production host and keeps sessions and simulated decisions in a process-local dictionary. Neither adapter uses a local table, repository or `IMemoryCache`. See the [Didit contract](Didit.md).
