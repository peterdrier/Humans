<!-- freshness:triggers
  src/Sections/Humans.Camps/**
-->
<!-- freshness:flag-on-change
  Camps use cases: discovery, registration, seasonal participation, camp editing, admin review, data access, roles and recorded affiliation. Functional rules live in Camps.md.
-->

# Camps use cases

Camps are self-organizing communities that participate in an event. Humans helps them publish information, register for each season and identify the humans responsible for camp roles.

[Camps.md](../Camps.md) owns the data model, event identity, registration and approval rules, visibility, role and membership behavior, Early Entry, notifications, APIs, routes and authorization. Each camp runs its own process for joining its community.

## US-20.1 — Browse camps

As a visitor or human, I want to browse and filter the public camp directory so I can discover communities that interest me.

## US-20.2 — Learn about a camp

As a visitor or human, I want to read a camp's public description, images and season information so I can decide whether to contact it. As a signed-in human, I want a facilitated way to contact its leads.

## US-20.3 — Register a camp

As a signed-in human, I want to register a new camp during an open registration period so my community can participate in the event.

## US-20.4 — Keep camp information current

As a camp lead or authorized camp admin, I want to maintain the camp's information, images and historical names so its listing stays current.

## US-20.5 — Return for another season

As a camp lead, I want to opt my existing camp into another open season so we can participate again without creating a duplicate camp.

## US-20.6 — Review registrations

As a Camps Admin or Admin, I want to review pending registrations and record an approval or a rejection with a reason so the public directory reflects reviewed camps.

## US-20.7 — Manage registration

As a Camps Admin or Admin, I want to open or close registration, publish registration guidance and set name-lock dates for an event so I can manage the seasonal registration process.

## US-20.8 — Remove an invalid camp

As an Admin, I want to remove an invalid or test camp so it does not remain in the system.

## US-20.9 — View another season

As a visitor or human, I want to view a camp's season information that is available to me for a specific event so I can understand its participation beyond the currently displayed season.

## US-20.10 — Integrate public camp data

As a website developer, I want public camp and placement data through the JSON API so I can integrate camp listings into another website.

## US-20.11 — Export registrations

As a Camps Admin or Admin, I want a CSV export so I can analyze camp registrations in a spreadsheet.

## US-20.12 — Identify camp responsibilities

As a camp lead or authorized camp admin, I want to assign humans to per-camp roles so the organization knows who is responsible each season. As a Camps Admin, I want to manage the role catalogue so it can evolve without code changes.

## US-20.13 — Record my camp affiliation

As a human who has joined a camp through its own process, I want to record my affiliation for a season so I can receive camp notifications, hold camp roles and receive eligible Early Entry allocations.
