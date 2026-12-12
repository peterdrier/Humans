<!-- freshness:triggers
  src/Sections/Humans.Gdpr/**
  src/Humans.Base/Gdpr/**
  src/Sections/Humans.Users/Services/AccountDeletionService.cs
  src/Sections/*/Section.cs
-->
<!-- freshness:flag-on-change
  Member export/deletion journeys or their canonical owner links may have changed. The Gdpr owner doc and contributor implementations own envelope, payload and retention contracts.
-->

# Personal Data Export and Erasure

Humans provides self-service access to a member's personal data and a deletion-request journey. Each section contributes only the data it owns. The export can include historical records under accounts merged into the member's current identity.

## Download journey

1. Open My Data and request the JSON download. Accounts using the guest surface can request the same export through its own-data download link.
2. Receive the complete export, including the resolved account identity and archived-account IDs that explain historical attribution. An Admin or Board role does not provide an export of someone else's data.
3. If a contributor fails, receive failed-download feedback rather than a silently incomplete file. The download response is not cached.

[The Gdpr section](../../../src/Sections/Humans.Gdpr/Docs/Gdpr.md) owns download routes, the JSON envelope and serializer, identity-chain calls, null/empty semantics, duplicate-key handling and failure behavior. Payloads change with the owning contributors; this document does not define a second schema or a roster to keep synchronized.

## Deletion journey

1. Request deletion from My Data. Users records the request and immediately revokes the memberships and roles covered by its deletion lifecycle.
2. Check the date shown. Without a hold, deletion becomes due 21 days after the request. A later ticket hold moves that date out. Cancel before the effective date to stop deletion. Cancellation restores neither team memberships nor roles. For example, a human who cancels the next day must still rejoin their teams and have any needed roles assigned again.
3. When eligible, the deletion job asks each contributor to erase or anonymize its own data, including its external-processor path where applicable. A failure leaves deletion retryable; account identity is erased last.
4. Receive the final courtesy confirmation through the no-persistence email path after the cascade completes.

[Users](../../../src/Sections/Humans.Users/Docs/Users.md) owns the grace period, ticket holds, merge-chain walk, lifecycle audit, cache invalidation and confirmation. Gdpr owns the per-ID erasure fan-out. Retained records and their reasons are declared by each contributor; erasure is not a promise that association and fiscal history disappears.

## Functional owners

- [Gdpr invariants](../../../src/Sections/Humans.Gdpr/Docs/Gdpr.md#invariants) and [IUserDataContributor](../../../src/Humans.Base/Gdpr/IUserDataContributor.cs) define the shared fan-out contract.
- Each section's contributor owns its slice constants, exported fields, ErasureDeclaration and idempotent erase implementation. An erasure-only contributor need not appear in the export; [MailerLite](../../../src/Sections/Humans.MailerLite/Docs/MailerLite.md) is such a path.
- [Financial-record retention](../../../memory/architecture/financial-records-never-erased.md) governs fiscal records. Other retained categories follow their contributor's declared basis rather than a central copy of those declarations here.
- [The member data guide](../../guide/YourData.md) explains the member-facing controls.

## Extending personal-data ownership

A section gaining personal data implements and registers its contributor alongside its own service, exports only its own records, and declares erasure or retention for every key it owns. The orchestrator needs no new section-specific branch. Existing contributor-discovery checks verify registrations and declarations; they cannot discover user-scoped data whose owner never implements the interface. The personal-data obligation remains a section design rule.
