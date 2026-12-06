<!-- freshness:triggers
  src/Sections/Humans.Shifts/Services/ShiftManagementService.cs
  src/Sections/Humans.Shifts/Models/ShiftBrowsePageBuilder.cs
  src/Sections/Humans.Shifts/Views/Shifts/Index.cshtml
  src/Sections/Humans.Shifts/Views/Shifts/_DepartmentCoveragePieRow.cshtml
-->
<!-- freshness:flag-on-change
  Coverage calculations, department rollup or browse filter interaction changed.
-->

# Department Coverage Pies

The pies above `/Shifts` help volunteers find departments that need more help within the selected date window.

## User Stories

### US-Pie.1: See Each Department's Fill at a Glance
Compare departments' filled and requested volunteer hours, with counts available in the tooltip and accessible label. Dismiss the filter hint even when browser storage is unavailable.

### US-Pie.2: Filter Browse by Clicking a Pie
Select a department by clicking its pie; click it again to clear that choice. Keep the current date window while narrowing the rota list.

### US-Pie.3: Promoted Sub-Teams Get Their Own Pie
Find a promoted sub-team beside its parent and select it independently. Ordinary sub-team work contributes to its department instead.

## Functional Contract

[Shifts invariants — department coverage pies](../Shifts.md#invariants) owns eligibility, hour calculations, signup statuses, date filtering, display order and hint persistence. The adjacent department-filter rule defines which rotas a selected pie includes.

## Related Features

- [Shift Management](shift-management.md)
- [Day Filter](day-filter.md)
