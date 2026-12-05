<!-- freshness:triggers
  src/Sections/Humans.Events/**
-->
<!-- freshness:flag-on-change
  /Events/Browse filters, favourites toggling, and category opt-out behavior. Review when the browser views, EventsController, or EventService change.
-->

# In-App Guide Browser

Active members discover published activities inside Humans without switching to an external guide client. [Events.md](../Events.md) owns access, filtering, recurrence, favourites and category-preference rules; [Event Guide Management](Events-feature.md) covers authoring and moderation.

## User Stories

### US-27.1: Browse approved activities

As an active member, I open the guide browser to see approved activities grouped by day and start time, including separate recurring occurrences. An empty result tells me no activities match.

### US-27.2: Narrow the programme

As a member planning a day, I combine day, category, shared-venue and keyword filters, see the current selection, and clear it when I want to start again.

### US-27.3: Read activity details

As a member deciding what to attend, I read the description, category, time, duration, host and camp or shared-venue location directly in the activity's list entry.

### US-27.4: Save activities while browsing

As a member, I toggle favourites from the list, filter to my favourites, and open My Schedule to review my plan.

### US-27.5: Apply category preferences

As a member, I want my saved category exclusions applied while browsing so the results respect my choices.
