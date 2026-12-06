<!-- freshness:triggers
  src/Sections/Humans.Campaigns/**
-->
<!-- freshness:flag-on-change
  Campaign use cases: prepare individualized codes, distribute them to teams, review assignments and redemption, and retrieve one's own codes. Functional rules live in Campaigns.md.
-->

# Campaign use cases

Campaigns distribute individualized codes to humans, such as presale codes for partner events. Admins send them in targeted email waves, and recipients can find their assigned codes later.

[Campaigns.md](../Campaigns.md) owns lifecycle transitions, authorization, code import/generation, wave eligibility, grant persistence, resend behavior and redemption tracking. [Email.md](../../../Humans.Email/Docs/Email.md) owns communication categories and unsubscribe behavior.

## Prepare a campaign

As an Admin, I want to prepare a campaign's message and import its codes so I can organize a distribution before sending it.

As an authorized ticketing operator, I want to generate discount codes through the ticket vendor so I can populate a campaign without preparing a separate import file.

## Distribute codes to a team

As an Admin, I want to preview and send a wave to a team so its eligible humans receive their codes. I want to resend an individual grant when its email could not be queued.

## Review progress

As an authorized campaign reviewer, I want to see assignments and redemption so I can understand the distribution's progress. As an Admin, I want to close a completed campaign.

## Find my code

As a recipient, I want to find my assigned campaign codes on my profile so I can use them without searching old email.
