<!-- freshness:triggers
  src/Humans.Web/**
  tests/Humans.Web.Tests/**
-->
<!-- freshness:flag-on-change
  Recheck the Shell's access gates, discovery and diagnostic boundaries when their enforcement changes.
-->

# Web · Shell

People enter Humans here, choose their language, sign in and find the work they can do. Operators can see which parts of the site are running and diagnose a failed request.

## Questions

| What does someone need? | Where the answer comes from |
|---|---|
| Can I come in, resume signup or use a gate terminal? | Account collects proof and sends the outcome back to the browser. Users and Auth manage identity. |
| Where do I go next? | The name and membership checks precede the signed-in dashboard. Sections contribute alongside the Shell's shortcuts. |
| Who looks after this, and how was it made? | About brings together active role assignments, project statistics and the logo archive. |
| What can I manage? | The admin frame combines authorized destinations, work queues and shortcuts. |
| Is the site working? | Health probes, version, metrics and upload totals answer different operational questions. |

## Structure

Discovery supplies the running sections to the host and the complete inventory to diagnostics. The request pipeline establishes identity, preferences and access. Page composers select contributions in display order. Sections own decisions and records. The platform context holds data protection keys.

## Invariants

- A signed-in visit to Home still goes through membership checks. A terminal account needs an explicit terminal allowance on a protected action. See `MembershipRequiredFilter.cs#OnActionExecutionAsync`.
- A signup form with invalid names leaves the link unspent. See `AccountController.cs#CompleteSignup`.
- Error detail requires Board or Admin authorization. Unknown URLs can still return a public 404. See `HomeController.cs#Error` and `Program.cs#MapFallback`.
- Check a dashboard row before reading its value and each tool before offering it. See `AdminSummaryViewComponent.cs#InvokeAsync` and `AdminNavItems.cs#VisibleAsync`.
- The static file provider withholds profile pictures, issue files and expense attachments from direct lookup and directory listings. See `GatedUploadsFileProvider.cs#IsGated`.
- A missing dependency appears in diagnostics. Discovery does not cascade a section's deactivation to its consumers. See `SectionActivation.cs#UnmetDependencies` and `SectionDiscoveryExtensions.cs#ActiveSections`.

## Seams

No specified extension awaits implementation.

## Deliberately omitted

No host registry of section routes or job schedules. No copy of a member record for the dashboard. No fallback to a zero inventory when storage fails.

## Load-bearing choices

- MVC needs extra discovery for internal controllers and components so a routable type can stay inside its section.
- Project references ship sections. Assembly references reveal which ones the Shell consumes directly.
- A failed database handover can leave the database partly updated. A separate halt page can run without the normal services.
- Validation messages resolve at request time because MVC shares metadata across cultures.

## History

| Run | Date | Result | PR |
|---|---|---|---|
| [Web](../../../docs/health/runs/2026-12-12-Web.md) | 2026-12-12 | Shared upload checks and section discovery, simplified diagnostics and Staff | [peterdrier/Humans#3167](https://github.com/peterdrier/Humans/pull/3167) |
