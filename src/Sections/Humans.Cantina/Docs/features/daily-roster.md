<!-- freshness:triggers
  src/Sections/Humans.Cantina/**
-->
<!-- freshness:flag-on-change
  Cantina roster use cases: weekly shopping, week navigation, offline export, privacy and daily meal preparation. Functional rules live in Cantina.md.
-->

# Cantina roster use cases

The kitchen plans shopping and batch preparation across a week, then needs a person-by-person view when preparing a particular day's food. These are different views of the same on-site cohort.

[Cantina.md](../Cantina.md) owns roster eligibility, dates and arrival-day rules, aggregation, disclosure and export authorization, audit, data sources and CSV formats. [Dietary information use cases](dietary-nudge.md) describe how humans supply the answers.

## US-36.1 — Plan the week's meals

As an authorized roster viewer, I want the week's unique head count and dietary aggregates, with daily summary counts, so I can plan shopping and preparation without counting the same human repeatedly.

## US-36.2 — Plan another week

As an authorized roster viewer, I want to navigate between weeks so I can plan build, event and strike periods.

## US-36.3 — Work offline

As a Cantina Admin or Admin, I want weekly and daily CSV downloads so I can plan and prepare food without relying on a live browser session.

## US-36.4 — Protect dietary information

As a human supplying dietary answers, I want access limited to authorized readers and sensitive details disclosed through the audited path so guessing a roster URL does not reveal them.

## US-36.5 — Prepare one day's food

As an authorized roster viewer, I want to see the humans on site for one day and their dietary requirements so I can prepare the right portions for that day.
