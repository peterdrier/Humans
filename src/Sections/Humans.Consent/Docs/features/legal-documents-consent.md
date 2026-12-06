<!-- freshness:triggers
  src/Sections/Humans.Consent/**
-->
<!-- freshness:flag-on-change
  Legal-document use cases: outstanding consent, translated content, explicit agreement, document management, GitHub sync and re-consent. Functional rules live in Consent.md.
-->

# Legal documents and consent use cases

Humans need to understand the legal documents relevant to their participation and record an explicit agreement to the version they reviewed. The organization needs to maintain those documents and preserve the consent record.

[Consent.md](../Consent.md) owns document/version storage, canonical language and translations, consent immutability, required-document rules, review, notifications, grace periods, sync and authorization. [Onboarding.md](../../../Humans.Onboarding/Docs/Onboarding.md) owns how consent completion participates in Volunteer admission.

## US-4.1 — Find outstanding consent

As a signed-in human, I want to see the required documents relevant to my teams and which still need my agreement so I can complete the outstanding steps.

## US-4.2 — Understand a document

As a signed-in human, I want to read the available translations before consenting so I understand what I am agreeing to.

## US-4.3 — Give explicit agreement

As a signed-in human, I want to explicitly agree to a document version so the system records the agreement I gave.

## US-4.4 — Manage documents

As a Board member or Admin, I want to create, edit and archive legal documents through the application so routine document management does not need a code deployment.

## US-4.5 — Maintain version-controlled content

As a document maintainer, I want the application to synchronize content maintained in GitHub so the legal team can use version control while humans read the current documents in Humans.

## US-4.6 — Review a changed document

As a human who previously consented, I want to be notified when a new version requires my agreement so I can review the change and consent again.
