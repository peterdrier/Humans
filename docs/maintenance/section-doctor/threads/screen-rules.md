# Screen rules

Runs on main: it needs a build. The section's screen-rule suggestions (HUM0058-HUM0071,
[`docs/design/screen-rules.md`](../../../design/screen-rules.md)) are old debt this routine burns
down until they become warnings on 2027-01-22 (peterdrier/Humans#3092). This thread cleans up; it never redesigns.

**List.** The switch on the section's own project, rebuilt (an up-to-date build prints nothing),
kept to the section's own paths (the build also lists every project it references):

```bash
dotnet build src/Sections/Humans.<X>/Humans.<X>.csproj -v quiet --no-incremental -p:ScreenRulesAsWarnings=true \
  | grep -E ': warning HUM00(5[89]|6[0-9]|7[01]):' | sed -E 's/ \[[^]]*\]$//' | sort -u \
  | grep -E 'src[/\\]Sections[/\\]Humans\.<X>[/\\]' > "$RUNDIR/assessment/screen-rules.txt"
```

No SDK: the thread does not run. `## Threads` says `skipped (no SDK)`, `## Skipped` says why.

**Kind of fix, per rule.** A run strikes only what it can verify.

| Rule | Kind | Fix |
|---|---|---|
| HUM0064 R45 alert role | a | `role="alert"` on `alert-danger`, `role="status"` on the rest |
| HUM0066 R49 confirm twice | a | drop the control's `data-confirm`, keep the form's |
| HUM0065 R47 table `.Empty` | b | `.Empty(...)`: what belongs here, what to do next |
| HUM0067 R69 resx wording | b | rewrite the value plainly, and its translation in every culture |
| HUM0069 R82 accessible name | b | `aria-label` or `alt` |
| HUM0058 R76 one-off styling | c | a Bootstrap utility, a shared component or a `--h-*` token |
| HUM0059 R59 coloured badge | c | `<status-badge>` for a state, the plain badge for a count or category |
| HUM0060 R53 hand-written table | c | `TableModel.For(...)` and `_Table` |
| HUM0061 R11 bare `<h1>` | c | `<page-header>` |
| HUM0062 R19 hand-rolled breadcrumb | c | `@section Crumbs` |
| HUM0063 R35 asterisk alone | c | "(optional)" on the fields that may be empty; needs words too |
| HUM0068 R72 currency specifier | c | `ToEuro()` |
| HUM0070 R86 inline handler | c | the handler in the page's script; exercise it in a browser |
| HUM0071 R87 string boolean | bug | the attribute is on whatever the value: a Behavior & bugs finding, never a cleanup strike |

- **a**, pure markup: no words, no visible change. The build and `.claude/razor-lint.sh` verify it.
- **b**, needs words: on a member page, a resx key in every supported culture (XML tooling); on an
  admin-only page, English in the view ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)).
- **c**, changes how the page looks: only a local run that can capture does it. Capture the page
  before and after with `tools/look-audit/local.sh` (seeded demo data, never QA or a preview), look
  at both, and post the after shots with `tools/look-audit/publish.sh`. No capture, no strike: the
  site is listed under `## Skipped` as `needs a capture`.

**Queue, never redesign.** A fix that needs a layout decision (which fields are optional, a table
that is not a plain list of rows, a page whose header is built by hand for a reason, a colour that
carries meaning no status has) is listed under `## Skipped`, not made. Leftovers file no ledger row:
the `screen-rules-suggestions` theme in `docs/architecture/debt-ledger.yml` covers every site.

**Cap: 40 sites a run,** of which at most 10 are kind b and 5 are kind c. Sites past the cap are not
strikeable items this run, so stopping there is not stopping early. Work a, then b, then c; one HUM
rule per commit, `doctor(<section>): screen rule R<n>`. These strikes add lines: the run's
smaller-and-clearer measure is judged on the rest of its diff.

**Return:** the listing's path, the sites struck per rule, the sites skipped with why.
