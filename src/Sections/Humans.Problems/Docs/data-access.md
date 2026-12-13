<!-- freshness:triggers
  src/Sections/Humans.Problems/**
-->
<!-- freshness:flag-on-change
  The tableless Problems orchestration and contributor contract.
-->

# Problems - Data Access

### ProblemsProvider

`ProblemsProvider` (scoped, `IOrchestrator`) reads `IEnumerable<IProblemsFanout>`
sequentially. It owns no repository, DbContext, data or cache. Contributors authorize
and read through their owning services; the provider validates and aggregates DTOs.
