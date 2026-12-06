<!-- freshness:triggers
  src/Sections/Humans.Audit/**
-->
<!-- freshness:flag-on-change
  Audit use cases: investigate automated/admin changes, inspect entity history and understand the action catalog. Functional rules live in Audit.md.
-->

# Audit log use cases

The Board needs to understand changes made by automation and by admins on people's behalf. A structured history makes those changes traceable beyond operational text logs.

[Audit.md](../Audit.md) owns the data model, permanent/temporary retention rules, writer and viewer contracts, rendering, routes and authorization. Each writing section documents its own audit actions.

## Investigate a change

As a Board member or Admin, I want to find and filter recorded changes so I can understand what happened, when it happened, and whether a human or an automated job performed it.

## Read an entity's history

As a human viewing an entity I may access, I want to see its relevant audit history beside the entity so I can understand how it reached its current state.

## Understand the action catalog

As a Board member or Admin, I want to see the actions the system records so I can interpret entries and understand which records are retained permanently.
