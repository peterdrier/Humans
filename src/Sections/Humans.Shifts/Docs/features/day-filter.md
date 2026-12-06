<!-- freshness:triggers
  src/Sections/Humans.Shifts/Controllers/ShiftsController.cs
  src/Sections/Humans.Shifts/Models/ShiftBrowsePageBuilder.cs
  src/Sections/Humans.Shifts/Views/Shifts/Index.cshtml
-->
<!-- freshness:flag-on-change
  The single-day browse control or its openings-first presentation changed.
-->

# Day Filter

Volunteers use the day dropdown on `/Shifts` to find work on a day they are free (nobodies-collective/Humans#889).

## User Stories

### US-Day.1: Filter the Browse Page to One Day
Pick a labeled calendar day, refresh or bookmark the result, and combine it with department and tag choices. Choose All Days to return to browsing without a single-day selection.

### US-Day.2: Openings-First Ordering When a Day Is Selected
See the rotas with the most openings first. Fully booked rotas remain available at the bottom, so volunteers can still inspect their signups.

## Functional Contract

[Shifts invariants — browse-page day filter](../Shifts.md#invariants) owns query precedence, dropdown population, labels and ordering. The control inherits the browse page's authorization and rota visibility rules.

## Related Features

- [Shift Management](shift-management.md)
- [Department Coverage Pies](department-coverage-pies.md)
