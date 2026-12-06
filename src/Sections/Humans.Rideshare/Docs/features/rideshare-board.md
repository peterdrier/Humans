<!-- freshness:triggers
  src/Sections/Humans.Rideshare/**
-->
<!-- freshness:flag-on-change
  Trip/request/interest state machines, the offer-create auto-seed rule, and the notification
  triggers — review when Rideshare controllers, service, or entities change.
-->

# Rideshare Board

Humans find rides by inspecting a members-only map and contacting each other; the app does not broker payments or match people automatically. [Rideshare.md](../Rideshare.md) owns event scope, routes, capacity, state changes, access, notifications and privacy. The [design of record](../2026-06-14-rideshare-section-design.md) records the original decisions.

## User Stories

### US-1: Offer a ride

As an active human with a vehicle, I post my route, dates, available seats, luggage space and cost-sharing expectations so riders can find me. A paired inverse leg helps me offer both directions; I can edit or cancel my own offer later.

### US-2: Request a ride

As an active human looking for transport, I post my pickup point, desired date, party size and luggage so a driver can offer space. I can update or cancel my own request.

### US-3: Browse the board

As an active human, I select a date and direction, inspect offer routes and request pins, and open a person's card to find a suitable ride by eye.

### US-4: Express and decide interest

As a rider, I express interest in an offer; as a driver, I can answer a request using my trip. The posting owner accepts or declines, and either participant can withdraw an eligible match. The notices tell us when to continue arranging the ride ourselves.

### US-5: Configure the event

As a RideshareAdmin or Admin, I set the active event's destination and travel windows and inspect its season statistics. Board can read those facts without changing settings.

### US-6: Inspect the operational day roster

As a RideshareAdmin, Board member or Admin, I inspect all trips covering a day, including full and cancelled ones and their accepted rider rosters, so I can investigate an incident or understand what ran. These rosters are absent from the member map board.
