<!-- freshness:triggers
  src/Sections/Humans.CityPlanning/**
  src/Sections/Humans.Containers/**
-->
<!-- freshness:flag-on-change
  Site-map use cases: overview, camp placement, collaboration, history, placement schedules, imports/exports and containers. Functional rules live in CityPlanning.md and Containers.md.
-->

# City Planning use cases

City Planning gives humans a view of the event layout and lets camp leads and map admins coordinate placements. Container records and their photos belong to the Containers section; the map composes that data with camp placements and official zones.

[CityPlanning.md](../CityPlanning.md) owns map routes, placement phases, geometry and collaboration rules, authorization and history. [Containers.md](../../../Humans.Containers/Docs/Containers.md) owns container records, images and placement storage. [Camps.md](../../../Humans.Camps/Docs/Camps.md) owns camp identity and season participation.

## Overview

- **US-38.1 — Read the site map:** As a signed-in human, I want an overview of zones, camp placements and containers so I can understand the site layout.
- **US-38.2 — Reach my map tasks:** As a camp lead or map admin, I want links to the placement work available to me so I can move from the overview to the task I need.

## Camp placement

- **US-38.3 — View placements:** As a camp lead or map admin, I want to see existing camp placements, names, sound zones and warnings so I can plan in context.
- **US-38.4 — Place my camp:** As a camp lead, I want to draw my camp's placement during the open phase so it appears in the shared layout.
- **US-38.5 — Adjust a placement:** As an authorized editor, I want to reshape or move a placement so I can respond to changes in the layout.
- **US-38.6 — Notice spatial conflicts:** As a placement editor, I want boundary, overlap and sound-zone warnings so I can identify conflicts before treating a placement as settled.
- **US-38.7 — Inspect placement history:** As a map user, I want to see earlier placement versions; as a map admin, I want to restore a version when needed.
- **US-38.8 — Collaborate live:** As a placement editor, I want to see other editors and their saved changes so I can coordinate work on the same map.
- **US-38.9 — Understand the phase:** As a camp lead, I want to see the current placement phase and schedule so I know when I may place or adjust my camp.
- **US-38.10 — Override the schedule:** As a map admin, I want to force placement open or closed and later follow the schedule again so I can handle exceptions.
- **US-38.11 — Set the schedule:** As a map admin, I want to configure the event's placement schedule so phase changes follow it automatically.
- **US-38.12 — Maintain the boundary:** As a map admin, I want to upload, download or remove the placement boundary so editors see the allowed area.
- **US-38.13 — Maintain official zones:** As a map admin, I want to manage named official-zone overlays so everyone sees the reference layout.
- **US-38.14 — Export placements:** As a map admin, I want all placements as GeoJSON so I can use them in other planning tools.
- **US-38.15 — Place for a camp:** As a map admin, I want to add a placement for an unmapped camp season so I can act on its behalf.
- **US-38.16 — Measure distances:** As a signed-in map user, I want a ruler so I can estimate distances while planning the layout.
- **US-38.24 — Import placements:** As a map admin, I want to preview and import GeoJSON matched to camp seasons so I can bring existing placement work into Humans.

## Containers

The inventory at `/Containers/Admin` covers all events. The placement sidebar shows the number and cover photo for each editable container. Map admins can print the selected event's planned deliveries from its Containers page. Each placed container gets one A4 sheet with its identification, planned coordinates and a local map drawn from the event's saved features. Unplaced containers stay off the delivery sheets.

- **US-38.17 — Manage containers across camps:** As a map admin, I want to manage the event's containers so I can maintain the shared inventory.
- **US-38.18 — Manage my camp's containers:** As a camp lead, I want to maintain my own camp's containers across seasons so their records stay current.
- **US-38.19 — Identify containers by photo:** As an authorized container editor, I want to maintain container photos so people can recognize the physical units.
- **US-38.20 — Find unplaced containers:** As a container planner, I want to distinguish placed and unplaced units so I can see what still needs a location.
- **US-38.21 — Export container placements:** As an authorized planner, I want the container placements I may export as GeoJSON so I can use them outside the map.
- **US-38.22 — Place containers:** As an authorized planner, I want to position and rotate containers during the placement phase so the map reflects their intended locations.
- **US-38.23 — Manage the container phase:** As a map admin, I want to open or close container placement independently of camp placement so I can coordinate its separate timing.
- **US-38.25 — Add placement instructions:** As an authorized placement editor, I want notes and a sketch on a container's seasonal placement so the people positioning it have the needed instructions.
