<!-- freshness:triggers
  src/Sections/Humans.Consent/Views/Consent/**
  src/Sections/Humans.Consent/Views/Legal/**
  src/Sections/Humans.Users/Views/Profile/Index.cshtml
  src/Sections/Humans.Gdpr/Views/User/**
  src/Sections/Humans.Consent/Views/AdminLegalDocuments/LegalDocuments.cshtml
  src/Sections/Humans.Consent/Views/AdminLegalDocuments/CreateLegalDocument.cshtml
  src/Sections/Humans.Consent/Views/AdminLegalDocuments/EditLegalDocument.cshtml
  src/Sections/Humans.Consent/Controllers/ConsentController.cs
  src/Sections/Humans.Consent/Controllers/LegalController.cs
  src/Sections/Humans.Consent/Controllers/AdminLegalDocumentsController.cs
  src/Sections/Humans.Consent/Services/**
  src/Sections/Humans.Gdpr/Services/**
  src/Sections/Humans.Onboarding/**
  src/Sections/Humans.Consent/Domain/LegalDocument.cs
  src/Sections/Humans.Consent/Domain/DocumentVersion.cs
  src/Sections/Humans.Consent/Domain/ConsentRecord.cs
  src/Sections/Humans.Consent/Data/LegalDocumentConfiguration.cs
-->
<!-- freshness:flag-on-change
  Consent signing flow, document versioning, Consent Admin queue, immutability of consent records, and GDPR data export/deletion. Review when consent/legal views, services, or entities change.
-->

# Legal & Consent

## What this section is for

Legal & Consent is how the collective keeps its paperwork honest. Every [human](Glossary.md#human) who joins agrees to a small set of legal documents, and every agreement is recorded with a timestamp, a content hash, and the IP and device you consented from. This lets the org operate under GDPR in Spain and the EU: explicit, auditable, reversible at your request.

This section also surfaces your two core GDPR rights: a copy of everything the org holds about you (Article 15), and account deletion (Article 17).

![TODO: screenshot — Consents index page showing required documents grouped by category]

## Key pages at a glance

- **Your consents** (`/Consent`) — any signed-in human reviews documents they've signed and re-signs when versions change.
- **My Data** (`/Consent/MyData`) — Download my Data (Article 15) and Account Deletion (Article 17).
- **Statutes** (`/Legal`) — anyone, including signed-out visitors, reads the association's current statutes (pulled directly from GitHub).
- **Consent review queue** (`/Consent/ReviewQueue`) — [Consent Admin](Glossary.md#consent-admin), [Board](Glossary.md#board), and [Admin](Glossary.md#admin) view new signups and clear, flag, or reject them.
- **Manage documents** (`/Legal/Admin/Documents`) — Board and Admin create, edit, archive, and publish legal documents.

## As a [Volunteer](Glossary.md#volunteer)

**Signing your consents.** When you first sign in, you'll see documents grouped by team. The Volunteers team's documents apply to everyone; team-specific ones appear once you join that team. Open each document, read it, and tick the explicit consent checkbox. Tabs let you switch between languages — Spanish (Castellano) is always the canonical, legally binding version; other tabs are marked as translations. The checkbox is never pre-ticked.

**Your signed consent is a permanent record.** Once you tick the box, the system writes an immutable entry: which document version, when, from what IP and browser, and a hash of the exact text you agreed to. Nobody — not Admin, not the database owner — can alter or remove it. This is what makes the audit trail trustworthy, and what protects you in any dispute about what you agreed to.

**Viewing your consent history.** From `/Consent` you can see every document you've signed, its version, and whether it's still current. If a document has been updated, you'll see an "Action required" badge and will need to re-sign. There's a per-document grace period (seven days by default) before a missing re-consent affects your team membership.

**Downloading your data (Article 15).** Open `/Consent/MyData` from your profile and choose **Download My Data**. The JSON file covers your account and may mask some fields. If the download fails, try again.

**Requesting account deletion (Article 17).** Request deletion on My Data. Roles and team memberships end immediately and cancelling won’t restore them automatically. Cancel before the erase date shown. See [Your data & privacy](YourData.md#delete-your-account) for the earliest date, ticket holds and retained records.

## As a Coordinator (Consent Admin)

Consent Admins record their assessment of a human’s consents. [App access and Volunteers team membership](Onboarding.md) are evaluated separately.

**Reviewing the queue.** Open `/Consent/ReviewQueue`. A pending review can appear before the human has signed every document. Check the signature count, then open the record to see the signed versions and timestamps.

**Clearing, flagging, or rejecting.** From a record's detail page, three actions:

- **Clear** — records a satisfactory review. It grants no access, adds nobody to a team and leaves outstanding signatures due.
- **Flag** — records a concern for Board or Admin to follow up. It's annotation only — it does not remove the human from any team or affect their access.
- **Reject** — the actual way to keep someone out. It blocks their signup and removes their access; flagging alone does not.

Consent Admins cannot edit legal documents or publish new versions — that's a Board or Admin function.

## As a Board member / Admin

**Managing documents.** `/Legal/Admin/Documents` lists every legal document. Each belongs to a team (Volunteers = applies to everyone), has a configurable grace period (default 7 days), and can be linked to a GitHub folder for version-controlled editing. You can create, edit, archive, and trigger manual syncs. The only field you can change on a past version is its changes summary.

**Publishing a new version.** When the canonical Spanish file's commit SHA changes in GitHub, the next sync job (or a manual sync from the document's edit page) creates a new version automatically. Every non-initial version is flagged as requiring re-consent — humans on the affected team are notified and their consent status returns to "action required" until they sign. Old consent entries stay in the audit trail forever.

**Flagged queue.** Flagged checks from Consent Admins land back in the same `/Consent/ReviewQueue` queue. Resolve by clearing the human or rejecting their signup.

## Related sections

- [Profiles](Profiles.md) — consent status lives on the profile; it links to the My Data page for download/delete.
- [Onboarding](Onboarding.md) — entering your legal name unlocks app access; signing all required documents (plus name) admits you to the Volunteers team.
- [Admin](Admin.md) — document management and flagged-review queue.
