<!-- freshness:triggers
  src/Sections/Humans.Cantina/**
  src/Sections/Humans.Users/Section.cs
-->
<!-- freshness:flag-on-change
  Dietary and medical prompt use cases: optional answers, declining, editing later and reminders beside shift signup. Functional rules live in Cantina.md and Users.md.
-->

# Dietary information use cases

The kitchen needs food preferences and allergy information to plan meals. Humans may supply their own answers or decline; the prompts should help them make that choice without preventing shift signup.

[Cantina.md](../Cantina.md) owns dietary storage, optional-answer and decline behavior, prompt eligibility, roster disclosure and data rights. [Users.md](../../../Humans.Users/Docs/Users.md) owns medical information and its access rules. [Roster use cases](daily-roster.md) describe the kitchen's read side.

## US-35.1 — Notice an unanswered dietary prompt

As a signed-in human, I want a reminder when my dietary information is unanswered so I can decide whether to share it with the kitchen.

## US-35.2 — Answer or decline

As a signed-in human, I want to save my food preferences and relevant allergy or intolerance details, or choose not to answer, so the recorded choice reflects my wishes.

## US-35.3 — Record medical information separately

As a signed-in human, I want a separate way to record medical information so I can keep it apart from the kitchen's dietary answers.

## US-35.4 — Change my answers later

As a signed-in human, I want to reach these forms from my profile so I can update my information or replace an earlier decline with answers.

## US-35.5 — Respond while arranging shifts

As a human signing up for shifts, I want a gentle reminder with a way to answer or decline, while remaining able to sign up without supplying dietary information.
