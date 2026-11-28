<!-- freshness:triggers
  src/Sections/Humans.Events/**
-->
<!-- freshness:flag-on-change
  Event submission window, moderation lifecycle, barrio event authority, favourites, category preferences, bulk upload rules, and print guide export — review when Events services/entities/controllers change.
-->

# Events

## What this section is for

Events is where you find out what's happening at the festival. Volunteers, camps, and collectives submit events for the programme — workshops, performances, rituals, and more — and once they're approved by moderators they appear in the public guide for everyone to browse.

If you run a camp or a workshop space, you can submit events on behalf of your camp during the submission window. Individual volunteers can submit their own events too. Everyone can save events to their personal favourites and hide categories they'd rather not see.

## Key pages at a glance

- **Browse events** (`/Events/Browse`) — the full programme of approved events, searchable and filterable by day, category, venue, keyword, or favourites only
- **Submit a camp event** (`/Events/Barrio/{slug}/Submit`) — submit an event on behalf of your camp (camp & workshop leads)
- **Bulk upload** (on each barrio block of `/Events/MySubmissions`) — upload a CSV of camp events all at once
- **Moderation queue** (`/Events/Moderate`) — review pending submissions (moderators only)
- **Dashboard** (`/Events/Dashboard`) — submission and approval statistics (moderators only)
- **Export** (`/Events/Export`) — download a CSV or the printable guide for print production (moderators only)
- **Settings & categories** — the submission window on the Event guide tab of `/Settings` (`/Settings#event-guide`); categories and venues under `/Events/Admin` (moderators only)

## As a Volunteer

### Browse the programme

Go to `/Events/Browse` to see every approved event in the guide. Filter by day, category, venue, keyword, or favourites only to find what interests you.

### Make it your own

Hide categories you're not interested in, and your choices are saved to your profile and applied whenever you browse. Save individual events to your favourites to build a personal schedule. For recurring events, you can heart a specific day — the heart on each occurrence only saves that day to your schedule. A camp's approved events are also listed on its detail page in [Camps](Camps.md), with the same favourite heart — so you can build your schedule while browsing barrios.

### Submit an event

During the submission window, you can submit your own event. Give it a title (up to 80 characters), a description (up to 450 characters), a category, a start time, and a length between 15 minutes and 24 hours. You can optionally add a venue, a location note, and a host name. Once submitted, it waits for a moderator to approve it before it shows up in the public guide.

If your event is sent back for edits or turned down, you'll get an email. You can fix it and resubmit even after the window has closed.

![TODO: screenshot — event submission form with title, description, category, start time, and length fields]

### Check your submissions

Your submitted events show their status: **Pending**, **Approved**, **Rejected**, **Resubmit requested**, or **Withdrawn**. You can withdraw a submission while it is pending or approved.

### Submitting events for your camp (camp & workshop leads)

If you're a camp lead or workshop lead, you can submit and manage events for your camp at `/Events/Barrio/{slug}/Submit`. The same submission window and moderation steps apply, and your camp's events show up in your submissions list.

Got a lot to enter? Use the **bulk upload** form on your barrio's block of `/Events/MySubmissions` to add them all from a spreadsheet (CSV). Every row is checked before anything is saved — if one row has a mistake, nothing is saved, so you can fix it and try again.

## As a Board member / Admin (Events Admin)

The tasks below need the **Events Admin** or **Admin** role. The Board can open the moderation queue, dashboard, categories, venues and export page read-only, but can't act on events, change settings or download the CSV.

### Review the moderation queue

Go to `/Events/Moderate` to see everything waiting for review. You can **approve** an event, **reject** it, or **send it back** to the submitter for edits — rejecting and sending back require a reason. Whatever you decide, the submitter is emailed automatically. The decision history is kept; nothing is overwritten. You can only act on events that are still pending.

### Manage the programme

On the Event guide tab of `/Settings` (`/Settings#event-guide`), set the submission window (open and close dates) and the guide publish date. Manage event categories from `/Events/Admin/Categories` and the list of venues people can pick when submitting from `/Events/Admin/Venues`.

### Dashboard and export

`/Events/Dashboard` gives you the at-a-glance numbers. When it's time for print, download a CSV or the printable guide of approved events from `/Events/Export`.

## Related sections

- [Camps](Camps.md) — camp events are submitted under a camp; camp-lead authority is managed in Camps.
