# section-doctor — TicketTailor — 2026-12-03

- Invocation: unattended (coordinator note: follow README as an unattended run)
- Anchor commit: `12bd4e1f2` (origin/main at branch point); branch `section-doctor/2026-12-03T060934Z`.
- Budget: 2.5h.
- PR: peterdrier/Humans#2888

## Assessment summary

- 2026-12-03 session: SDK, `dotnet-ef` and reforge present; full build and test ran. No live render (the section has no pages).
- Re-doctor against `0822d24649c0`: the diff since the last run reworked the page walk onto `ApiClientBase`, tightened order, ticket and event validation, and left void/issue in place.
- The behavior read (3b) found the section still carrying ticket void and reissue although the transfer pages that called them were removed in #2545: nothing in the application reaches either member. The target is regenerated without them.
- Discount-code creation was the one request still outside `ApiClientBase`'s send path, so a vendor timeout escaped as `TaskCanceledException`, against the documented `HttpRequestException` contract.
- The previous target had drifted: a check-in POST that no longer exists, "Shell binds" the settings where Tickets does, and stale cites. The target diff says the earlier target was wrong on those, and the section moved on void/issue.
- Independence check: pass. Findings 1 and 2 came from the target (the transfer flow named in the old shapes table no longer exists; the target's one-send-path structure).
- `reforge surface-score` was started in the background but its output never landed (the background job died with its shell); no figure is used.

## Findings

1. Ticket void and reissue (port members, DTOs, decorator pass-throughs, live client, stub state, tests) have no caller since the transfer pages were removed.
2. `GenerateDiscountCodesAsync` posted through `Http` directly; a timeout surfaced as `TaskCanceledException`, which the Shell's cancellation handler swallows as a 499 without logging.
3. The previous target described a check-in POST, said Shell binds `TicketVendorSettings`, omitted the 500-page cap and carried stale cites.
4. `TicketTailor.md` listed `src/Sections/Humans.Tickets/Section.cs` twice in its triggers and described void/issue and a transfer side effect.
5. Test comments restated the code or the production comment; one stub comment restated an `if`.
6. Tests thread reported the `check_in_at` fallback and the explicit-zero `created_at` as unpinned; both are pinned (`TicketTailorServiceTests.GetCheckInsAsync_SeveralScans_ReportsEarliest`, `TicketTailorServiceTests.GetOrdersAsync_ZeroTotalPending_IsKept`). Not a defect.
7. Tickets' sync and health check keep timeout catches the vendor port can no longer raise (off-section).
8. Many test names in this section break `Method_Condition_Result`.
9. `ticket-vendor-integration.md` (Tickets spec) described the void and reissue endpoints.

## Debt verified

- The section ledger had no rows; nothing to verify. The cap was not reached.

## Worked

- Finding 1: deleted across the adapter, the stub, Tickets' port, DTOs, caching decorator and both test projects; reviewer `doctor-reviewer-critical` approved with corrections (orphan using, two stale "transfer" mentions, a stray blank line), all applied. It tested: no production caller, every reference site in the diff, no dangling `cref`, stub behaviour-preserving, both architecture tests unaffected, other docs.
- Finding 2: routed through `SendAsync`; pinned by `TicketTailorServiceWriteTests.GenerateDiscountCodesAsync_Timeout_ThrowsHttpRequestException`; reviewer `doctor-reviewer-critical` approved after running the new test against the old code (it failed) and checking status codes, auth header, disposal and that no retry was added.
- Finding 3: target regenerated, cites re-anchored after the strikes.
- Finding 4: duplicate trigger removed; void/issue and transfer claims replaced.
- Finding 5: four comments cut or trimmed, done on main rather than by a sonnet executor.
- Finding 7: filed as `TICKETS-30` in `src/Sections/Humans.Tickets/Docs/debt.yml`.
- Finding 9: spec line now names the check-in read and the discount write.

## Skipped

- Finding 8: run-on test names are being renamed section by section in a separate effort; renaming here would collide with it.
- Comments thread proposals on the csproj comments: the same two comments sit in the section csproj convention across sections.
- Controller intent: the section has no controllers or view components.
- Prose & surface: no resx, no views, no navigation; InspectCode not run.
- Inbox: `peterdrier/Humans` has no open issue labelled `section:ticket-tailor`; `nobodies-collective/Humans` is outside this session's GitHub scope.
- Blocked sections passed over by the selector: Backdoor, Surveys.

## Retro

The selector picked a small, stable section, and that was right: the one real change in it since the last run, the removal of its only write caller elsewhere, is exactly what a re-doctor exists to notice, and no tool reports a port member whose last caller left in another section's PR.

Wasted motion: the Tests thread flagged two gaps that existing tests already pin, because it read test signatures rather than bodies; checking them on main cost little but the claims would have produced duplicate tests if taken at face value. The background build and reforge job died with its shell, so the surface score was lost.

Striking revealed the Tickets-side timeout catches the assessment missed: once every vendor request shares one send path, those arms are unreachable, which only shows up when reading the caller with the new contract in mind.

The target diff says the previous target was wrong in three places (check-in POST, settings binder, cites) and that the section itself moved: its shape is now reads plus one write.

## Needs Peter

- None.

## File coverage

| Path | Disposition |
|---|---|
| `src/Sections/Humans.TicketTailor/Contracts/README.md` | reviewed |
| `src/Sections/Humans.TicketTailor/Docs/TicketTailor.md` | changed, reviewed |
| `src/Sections/Humans.TicketTailor/Docs/data-access.md` | reviewed |
| `src/Sections/Humans.TicketTailor/Docs/debt.yml` | reviewed |
| `src/Sections/Humans.TicketTailor/Docs/health.md` | changed (regenerated), reviewed |
| `src/Sections/Humans.TicketTailor/Humans.TicketTailor.csproj` | reviewed |
| `src/Sections/Humans.TicketTailor/Properties/AssemblyInfo.cs` | reviewed |
| `src/Sections/Humans.TicketTailor/Section.cs` | reviewed |
| `src/Sections/Humans.TicketTailor/Services/StubTicketVendorService.cs` | changed, reviewed |
| `src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs` | changed, reviewed |
| `tests/Humans.TicketTailor.Tests/Architecture/TicketVendorArchitectureTests.cs` | reviewed |
| `tests/Humans.TicketTailor.Tests/Humans.TicketTailor.Tests.csproj` | reviewed |
| `tests/Humans.TicketTailor.Tests/SectionRegistrationTests.cs` | reviewed |
| `tests/Humans.TicketTailor.Tests/Services/StubTicketVendorServiceTests.cs` | changed, reviewed |
| `tests/Humans.TicketTailor.Tests/Services/TicketTailorServiceTests.cs` | changed, reviewed |
| `tests/Humans.TicketTailor.Tests/Services/TicketTailorServiceWriteTests.cs` | changed, reviewed |
| `tests/Humans.TicketTailor.Tests/Services/TicketTailorTestHost.cs` | reviewed |

## Threads

| Thread | How it ran | Model | Findings |
|---|---|---|---|
| Shape | main | main session | findings 1, 2 |
| Behavior & bugs | main | main session | finding 2 |
| Controller intent | did not run: no controllers or view components | — | none |
| Freshness | subagent (`doctor-reader`) | opus low | findings 3, 4 |
| Conformance | detectors on main; haiku not dispatched: every detector clean | — | none |
| Tests | subagent (`doctor-reader`) | opus low | findings 6, 8 |
| Prose & surface | self-run on main: no resx, views or navigation | main session | none |
| History | subagent (`doctor-reader`) | opus low | none |
| Comments | subagent (`doctor-reader`) | opus low | finding 5 |
| Inbox | self-run on main: peterdrier/Humans: covered; nobodies-collective/Humans: not covered: session GitHub scope | main session | none |

