<!-- freshness:triggers
  src/Sections/Humans.Email/**
  src/Sections/Humans.Email/Jobs/ProcessEmailOutboxJob.cs
  src/Sections/Humans.Email/Jobs/CleanupEmailOutboxJob.cs
  src/Sections/Humans.Settings/Domain/Setting.cs
  src/Sections/Humans.Settings/Contracts/SettingKeys.cs
-->
<!-- freshness:flag-on-change
  Outbox queue/process/cleanup behavior, retry/backoff config keys, global pause toggle, and admin dashboard route — review when OutboxEmailService, outbox jobs, or EmailController change.
-->

# Feature 21: Email Outbox

Members need transactional messages to survive a temporary mail-server outage. Operators need to see delivery attempts and recover failed messages. [Email.md](../Email.md) owns persistence exceptions, transport acceptance, retries, retention, authorization, configuration and audit rules.

## Use Cases

- A sending section queues a message so the member's request can finish while delivery proceeds in the background.
- An Admin investigates queued and failed messages in the outbox dashboard, then retries or discards a failed message.
- An Admin pauses sending from Settings during an operational intervention and resumes the queue afterward.
- An Admin reviews daily send/failure volume and top templates to understand traffic after individual sent messages have expired.
- An Admin reviews a historical daily-count backfill before confirming it; the preview makes the proposed work visible.
- A member checks their own outbox history from their profile; an authorized user administrator can inspect a member's history while helping them.
