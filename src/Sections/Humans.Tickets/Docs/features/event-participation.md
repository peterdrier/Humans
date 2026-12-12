<!-- freshness:triggers
  src/Sections/Humans.Tickets/Services/EventParticipationService.cs
  src/Sections/Humans.Tickets/Data/EventParticipationRepository.cs
  src/Sections/Humans.Tickets/Services/TicketSyncService.cs
  src/Sections/Humans.Tickets/Services/Checkout/TicketHolderParticipation.cs
  src/Sections/Humans.Tickets/ViewComponents/OnsiteChipViewComponent.cs
  src/Sections/Humans.Tickets/ViewComponents/MemberTicketStatusViewComponent.cs
-->
<!-- freshness:flag-on-change
  Participation declarations, sync/attendance transitions, onsite display or historical import changed.
-->

# Event Participation Tracking

Tickets records each human's yearly participation so members can declare non-attendance, operators can distinguish ticket holders from arrivals, and the system can avoid chasing people who are not coming.

## Member and Operator Journeys

### Declare non-attendance
Use the dashboard ticket card's declaration action when offered, or undo a previous declaration. An already recorded attendance receives refusal feedback rather than being overwritten.

### Follow ticket and attendance state
Holding a ticket bought through Humans establishes Ticketed participation; gate admissions establish Attended and the arrival time. Retired Ticket Tailor synchronization and historical contact import do not derive current participation. A purchase can supersede an earlier non-attendance declaration, while losing the last valid ticket can clear the sync-derived Ticketed record. A mistaken gate admission has its explicit undo path.

### Review outstanding tickets and arrivals
Operators inspect Who Hasn't Bought without including declared non-attendees. Members see their own Onsite since chip inside ticket holdings; authorized ticket readers can inspect it on another human's profile.

### Import historical participation
An Admin reviews a year's parsed CSV participation rows and explicitly confirms the backfill. Changed rows receive per-member audits.

## Functional Contract

[EventParticipation](../Tickets.md#eventparticipation) owns the data and lifecycle; [triggers](../Tickets.md#triggers) owns sync, Gate, merge and import behavior. [Tickets invariants](../Tickets.md#invariants) owns dashboard visibility and onsite presentation; [routing](../Tickets.md#routing) owns the declaration and import gates. Calendar dates/year come from Settings, not a calendar copy owned by Shifts. The existing Tickets export slice and retained-on-erasure policy remain canonical in that document.
