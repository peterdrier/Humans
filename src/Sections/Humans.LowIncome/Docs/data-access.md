<!-- freshness:triggers
  src/Sections/Humans.LowIncome/**
-->

# LowIncome — Data Access

### LowIncomeService

Checks the caller via Auth and looks up the human via Users. Delegates grant issue and removal to `IGrantWrite` with the acting admin. No local tables, repository or cache. See the [LowIncome contract](LowIncome.md).
