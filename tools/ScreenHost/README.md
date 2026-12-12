# Exercising the Humans screens

This is an opt-in test host for the Playwright screen suite. It starts the real
application in Testing mode with a disposable PostgreSQL container, synthetic
accounts and local provider doubles. Kestrel and the database port bind to IPv4
loopback. There is no connection string or target URL argument.

Use a development checkout with the repository .NET SDK, Docker, Node.js, npm
and the Playwright Chromium build selected by `tests/e2e/package-lock.json`.
Prime those dependencies and the `postgres:16-alpine` test image first. Start
with a clean environment without service credentials or connection overrides.
Keep the temporary directory private. It contains synthetic sign-in state,
screenshots, identifiers and logs.

## Run the browser checks

From the repository root in PowerShell, build the test host and prepare the
existing browser project. The host is separate from the application solution.

```powershell
dotnet build tools/ScreenHost
Push-Location tests/e2e
npm ci --ignore-scripts
npx --no-install tsc --noEmit
Pop-Location
```

In that terminal start a fresh host for each run. Copy the printed manifest
path and wait for the ready message. The host refuses to overwrite a manifest.

```powershell
$run = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$manifest = Join-Path $run.FullName 'screen.json'
Write-Output $manifest
$env:ASPNETCORE_ENVIRONMENT = 'Testing'
$env:DOTNET_ENVIRONMENT = 'Testing'
$env:OTEL_SDK_DISABLED = 'true'
$env:OpenTelemetry__OtlpEndpoint = 'http://127.0.0.1:1'
dotnet tools/ScreenHost/bin/Debug/net10.0/ScreenHost.dll $manifest
```

In a second terminal at the repository root, supply that path and use the
dedicated configuration. It rejects non-loopback origins. The normal browser
configuration targets a different environment.

```powershell
$env:HUMANS_SCREEN_MANIFEST = '<absolute path to screen.json>'
$results = Join-Path (Split-Path $env:HUMANS_SCREEN_MANIFEST -Parent) 'results'
Push-Location tests/e2e
npx --no-install playwright test --config screens.config.ts --output $results
Pop-Location
```

When the run finishes, press Enter in the first terminal to dispose of the
application and database. Close the second terminal or clear
`HUMANS_SCREEN_MANIFEST` before using the ordinary suite.

Keep the single worker and zero retries. The tests change language preferences,
camping plans, membership, Early Entry grants and settings on this disposable
installation. With `SCREEN_ENGLISH_ONLY=1` the navigation matrix runs in
English, while the separate language checks still use all supported cultures.
To rerun only the camping checks on a fresh host, append
`--project=screens free-camping.spec.ts` to the Playwright command.

## Interpret the results

- The manifest maps routes to actors and records. Test-only response headers
  distinguish a rendered MVC action from a login, denial or error page.
  Per-actor JSON files in the Playwright results capture the observed outcomes.
- Consent Admin exercises the queue and detail view. Shifts Admin can open
  their rota but cannot read the queue or detail. No decision is submitted.
- Four people receive zero-price Humans tickets. The historical barcode is
  seeded separately through the Tickets repository. Vendor sync is unnecessary.
- Camping tests compare what the member, peer, lead, outsider and anonymous
  visitor can see. They use desktop and touch-emulated phone viewports.
- The language checks compare selected headings with resources and record the
  open help dialogs. They cannot establish translation quality. Redirects,
  binary responses and intentionally blocked positive views are separate from
  rendered HTML coverage. The suite leaves votes in draft and does not send
  campaign waves or resale invitations.

## Run the separate localization report

After building the host, run the integration test in a clean terminal at the
repository root. This uses its own test database and needs no running ScreenHost.

```powershell
$env:HUMANS_INTEGRATION_TESTS = '1'
$env:RUN_LOCALIZATION_SWEEP = '1'
dotnet test tests/Humans.Integration.Tests --no-build --filter FullyQualifiedName~LocalizationCoverageSweep
```

Read `localization-sweep-report.md` at the repository root. Check the fixture
actions, remaining gaps, request errors and non-200 responses. The sweep is
report-only. A passing run can still contain untranslated text.
