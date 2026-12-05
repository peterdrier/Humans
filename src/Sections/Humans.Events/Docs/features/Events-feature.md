<!-- freshness:triggers
  src/Sections/Humans.Events/**
  src/Sections/Humans.Events/Contracts/**
-->
<!-- freshness:flag-on-change
  Submission/moderation workflow, Event state machine, bulk CSV upload rules, public /api/events surface, and email triggers. Review when Event Guide controllers, service, or entities change.
-->

# Event Guide Management

Camp organisers and individuals submit activities through Humans; moderators review them before publication. [Events.md](../Events.md) owns the current entities, permissions, submission window, state transitions, notifications, CSV contract and public API. The [in-app browser](27-guide-browser.md) describes the separate member discovery journey.

## User Stories

### US-26.1: Prepare the guide

As an EventsAdmin, I configure the guide edition and submission dates, then maintain categories and shared venues so organisers can submit for the current event.

### US-26.2: Submit camp activities

As a Camp Lead or Workshop Lead, I use my barrio's block on My Submissions to create activities and review their status alongside my personal submissions.

### US-26.3: Submit an individual activity

As an active member, I submit an activity at a shared venue, with an optional host and location note, so it can appear in the guide.

### US-26.4: Review submissions

As a moderator, I review pending submissions and overlap warnings, then approve, reject or request edits. Reasons let the organiser understand what to change; the moderation history records the decision.

### US-26.4b: Withdraw an activity

As a submitter or authorized moderator, I withdraw an activity that should no longer appear in the guide.

### US-26.5: Respond to feedback

As a submitter, I read the rejection or edit-request reason, revise the activity and resubmit it for review without losing its moderation history.

### US-26.6: Browse the published guide

As an attendee using a guide client, I discover approved activities and their recurring occurrences through the published API.

### US-26.7: Exclude unwanted categories

As an attendee, I save excluded categories so personalized guide results omit content I do not want to see.

### US-26.8: Build a personal schedule

As a signed-in attendee, I save activities or recurring occurrences as favourites and review my chronological schedule across devices.

### US-26.10: Manage a barrio programme by CSV

As a Camp Lead or Workshop Lead, I download the barrio's current programme from My Submissions, edit existing rows or add new ones, then upload it. Row feedback lets me correct the file before any changes are saved. Unchanged rows retain their status, and omitted rows remain untouched. The format is documented once in [Events.md](../Events.md#barrio-csv-format).

### US-26.9: Prepare the print guide

As a moderator, I open the printable guide to prepare the programme for the layout team. A managing operator can also download the approved-guide CSV; the printable page is HTML, not a generated PDF.
