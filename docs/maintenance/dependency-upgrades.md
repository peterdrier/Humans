# Weekly dependency upgrades

The Sunday slot of the [maintenance dispatcher](dispatcher.md) follows this doc to land one PR with every safe upgrade, so Monday's Dependabot run finds little or nothing. Dependabot stays on as the backstop (`.github/dependabot.yml`). Anyone can also run it by hand: "follow docs/maintenance/dependency-upgrades.md". A scheduled run never stalls on a permission prompt: [`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md).

## Scope

- NuGet: `Directory.Packages.props` (central package management) and `.config/dotnet-tools.json`.
- npm: `tests/e2e/package.json`.
- GitHub Actions: `uses:` refs in `.github/workflows/*.yml`.
- **Front-end libraries pinned in CDN URLs** (no package manager). Find them: `grep -rnE "cdn.jsdelivr.net|unpkg.com|cdnjs.cloudflare.com" src --include=*.cshtml --include=*.cs --include=*.js`. Known today: Bootstrap, Font Awesome, flag-icons (`_Layout.cshtml`, `_AdminLayout.cshtml`); jquery + validate (`src/Humans.Base/Views/Shared/_ValidationScriptsPartial.cshtml`); easymde (`MarkdownEditorTagHelper.cs`); chart.js (`wwwroot/js/site.js`); marked + dompurify (Agent HelpWidget view); maplibre, mapbox-draw, turf, signalr (CityPlanning views). Check each with `npm view <pkg> version`, bump the URL in place, update SRI hashes where present, and update the CSP allowlist in `src/Humans.Web/Middleware/CspNonceMiddleware.cs` if a CDN host changes. Add any CDN-pinned library the grep finds that this list lacks.
- **Docker image tags** in `Dockerfile`, `docker-compose.yml`, `deploy/**/docker-compose.yml` (e.g. `pretix/standalone`, postgres, redis). Patch and minor bumps are in scope; a Postgres major is a **Needs Peter** flag.
- **.NET SDK band** in `global.json`: bump to the latest feature band of the current major.
- **AI model catalog** `src/Sections/Humans.LLMs/Services/LLMModelCatalog.cs`, plus the `--model` pin in `.github/workflows/claude-review.yml`. Each week compare the catalog's model ids, effort levels and prices with <https://platform.claude.com/docs/en/about-claude/models/overview> and <https://platform.claude.com/docs/en/about-claude/pricing>: add new models, update prices, mark retired ones. Move the workflow pin to a current model.
- **About page package list** `src/Humans.Web/Views/About/Index.cshtml`: sync versions to `Directory.Packages.props` after the NuGet bumps.

Out of scope: moving the framework (`Microsoft.*`, EF Core, Npgsql) to a new major, and a new .NET major (and the packages that track it, such as Serilog.AspNetCore). Flag those under **Needs Peter**; don't raise a new .NET major until it is 4-6 months past GA (.NET 11: GA 2026-11-10).

## Steps

1. **Preflight.** Branch `deps/weekly-YYYY-MM-DD` off `origin/main`. If last week's upgrade PR is still open, finish this run first, then close the old one as superseded with a link.
2. **Inventory.** `dotnet list Humans.slnx package --outdated` (NuGet; also `--vulnerable --include-transitive`, and upgrade or report any hit), `npm outdated` in `tests/e2e`, the latest release tag of each action, then each extra scope item above. Pre-releases only where the current pin is already a pre-release.
3. **Review each candidate before applying it.** Read the release notes or changelog between the current and new version. Hold it back (with the reason) when:
   - the version was published less than 3 days ago (lets a compromised or broken release get yanked first);
   - the notes show a breaking change you can't fully fix this run;
   - ownership, license, or maintainers changed, or the package is deprecated;
   - it's a major bump that needs a design call.
4. **Move coupled packages together.** Hangfire.Core + Hangfire.AspNetCore (exact pin); AngleSharp + HtmlSanitizer; the `Microsoft.AspNetCore.*` / `Microsoft.EntityFrameworkCore.*` / `Microsoft.Extensions.*` 10.0.x band as one; Npgsql EF providers with each other. Comments in `Directory.Packages.props` name any other pins.
5. **Apply and fix.** One commit per package or coupled group, then a separate commit for any code it needed. Fix the code properly: new analyzer warnings get fixed, never suppressed ([`no-analyzer-suppressions`](../../memory/process/no-analyzer-suppressions.md)); API changes get ported (see the CsvHelper 34 port, `563a6a6ba`). If an EF Core or Npgsql bump changes a model snapshot, stop on that package and hold it back; never hand-edit migrations.
6. **Verify.** `dotnet build Humans.slnx -v quiet` and `dotnet test Humans.slnx -v quiet`, plus `dotnet format whitespace Humans.slnx --verify-no-changes`. For npm, `npx tsc --noEmit` in `tests/e2e`. A package that can't go green is reverted and held back, not forced.
7. **Open one PR** to `origin/main`, titled `chore(deps): weekly upgrades YYYY-MM-DD`, with:
   - **Upgraded:** table of package, from, to, and what changed or was fixed (one line each).
   - **Held back:** package, available version, reason. File an issue on peterdrier/Humans only for one that needs real work.
   - **Needs Peter:** numbered one-line decisions, if any. When there are any, add the `question` label to the PR ([`questions-for-peter`](../../memory/process/questions-for-peter.md)).
8. **Tend it** until CI is green, under the normal steward rules. If nothing is outdated, open no PR and say so in one line.
9. **Update your row** in `docs/architecture/maintenance-log.md` (Last Run, Next Due, one-line note).

## Dependabot PRs

Leave them alone: never push to or `update-branch` a Dependabot branch ([`never-update-branch-dependabot-prs`](../../memory/process/never-update-branch-dependabot-prs.md)). When this PR covers a version an open Dependabot PR proposes, Dependabot closes its own PR once main moves past it.
