# Consent — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `AdminLegalDocumentsController` | Class | `Board, Admin` | `PolicyNames.BoardOrAdmin` (`/Legal/Admin` — Documents CRUD, Archive, Sync, Versions/Summary all inherit); the writes check `Board, Admin` again in `ConsentCaller` |
| `ConsentReviewQueueController` | Class | `ConsentAdmin, Board, Admin` | `PolicyNames.ReviewQueueAccess` (`/Consent/ReviewQueue` and its detail page) |
| `ConsentReviewQueueController.Clear` / `.BulkClear` / `.Flag` / `.Reject` | Action | `ConsentAdmin, Board, Admin` | `PolicyNames.ConsentAdminBoardOrAdmin`; a Shifts Admin may read the queue but not act on it; Clear, BulkClear and Flag check the same roles again in `ConsentCaller` |
| `ConsentController` | Class | `[Authorize]` (authenticated) | `[AllowBeforeActiveMembership]` — the consent wall is reachable before admission |
| `LegalController` | Class | `AllowAnonymous` | — |
| `MyDataController` | Class | `[Authorize]` (authenticated) | `Index` carries `[AllowBeforeActiveMembership]` (the caller's own My Data page at `/Consent/MyData`; never takes a user id) |

## User parts

| Component | Slot | Who sees it | Enforcement |
|---|---|---|---|
| `ConsentReviewCardViewComponent` (consent check, rejection) | `UserPartSlots.AdminDetail` | `Admin` view mode on `/Users/Admin/{id}`: `UsersAdmin, Board, Admin` (the host page's policy) | in-component view-mode check + host policy |
| `RejectionReasonViewComponent` | `UserPartSlots.AccountStatus` | The member themself, on their own account-status wall, only while Rejected | `Self` view mode; the Gdpr host renders the slot for `UserState.Rejected` only |

## Policies registered here

| Policy | Roles | Consumed by |
|---|---|---|
| `PolicyNames.ConsentAdminBoardOrAdmin` | `ConsentAdmin, Board, Admin` | Onboarding's review queue (`OnboardingReviewController`); registered in `Section.cs` because the role is Consent's |
