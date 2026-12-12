<!-- freshness:triggers
  src/Sections/Humans.LowIncome/**
-->
<!-- freshness:flag-on-change
  Who may give or remove a Low Income grant, and the source key it passes to Grants.
-->

# LowIncome — Section Invariants

A stub for the future Low Income process. Today it is one Admin-only page that gives or removes a person's Low Income grant; the grant itself, its audit and the person's notice live in Grants.

## Concepts

- A **Low Income grant** is a grant under the one open Grants program whose issuer is a source with key `low-income` (`Section.SourceKey`). Grants Admin or Admin creates that program under Grants → Programs.

## Routing

`/LowIncome/Admin` (`LowIncomeAdminController`): Index (GET), Grant and Remove (POST). In the Admin sidebar as Low Income → Grants.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin | Gives or removes a person's Low Income grant, with an optional reason the person sees on removal |

## Invariants

- The section owns no tables and no migrations; its one service, `LowIncomeService`, refuses any caller who is not an Admin.
- Every action goes through `IGrantWrite` with source key `low-income` and the Admin as actor; Grants writes the row, the audit entry and the notice.
- A refusal from Grants (no open Low Income program, an unavailable recipient, a reason that is too long) is shown on the page as an error and logged as a Warning without a stack trace; it is never thrown.
- Any other failure in Grants propagates as an exception; the page never reports it as a refusal.

## Negative Access Rules

- Board, UsersAdmin, program managers and every other role **cannot** reach the page or post its actions (`PolicyNames.AdminOnly` on the class and on each POST), and `LowIncomeService` refuses them too (Admin from Auth's role cache).

## Triggers

- None of its own. Grants audits and notifies on every issue and revoke.

## Cross-Section Dependencies

- **Grants**: `IGrantWrite.IssueAsync` / `RevokeAsync`.
- **Auth**: `ISystemRoleService.IsUserAdminAsync` in `LowIncomeService`.
- **Users**: `IUserService` (the caller's surviving account); the person picker is Base's human-search view component.

## Architecture

**Owning services:** `LowIncomeService` (internal)
**Owned tables:** none
**Status:** (A) Migrated: born in its own project, 2026-10-21.

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `ILowIncomeService` | — | Nothing reads LowIncome |
| `ILowIncomeWrite` | — | Nothing writes LowIncome |
