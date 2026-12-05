<!-- freshness:triggers
  src/Sections/Humans.MailerLite/**
-->

# MailerLite Audience Debug Screen

An audience can drift after membership changes or retain a person's older address. Admins need to inspect the expected and remote lists before applying changes. [MailerLite.md](../MailerLite.md) owns audience computation, address selection, suppression, snapshots, authorization and sync rules.

## User Stories

- As an Admin, I compare the people expected in an audience with the subscribers currently in its MailerLite group so I can investigate a mismatch.
- As an Admin, I inspect proposed additions and removals without changing the group so I can review the scope before applying.
- As an Admin, I see subscriptions under a verified non-primary address alongside the person's current primary address so I can understand an apparent address swap.
- As an Admin, I page and sort each list independently while investigating a large audience.
- As an Admin, I apply the audience sync from the debug page after confirming its proposed counts, then read the result summary.
- As an Admin, I refresh the remote snapshot from the dashboard when I need current MailerLite state before reviewing again.
