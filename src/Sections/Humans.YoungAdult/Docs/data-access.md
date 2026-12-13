<!-- freshness:triggers
  src/Sections/Humans.YoungAdult/**
-->

# YoungAdult — Data Access

### YoungAdultService

Looks up the human through Users, the event through Settings and verification through Didit. Reads programs and active grants through `IGrantService` and delegates issue to `IGrantWrite`. No local tables, repository or cache. See the [YoungAdult contract](YoungAdult.md).
