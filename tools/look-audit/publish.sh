#!/usr/bin/env bash
# Posts the screenshots of a local.sh run as one comment on a PR; a re-run replaces the earlier comment.
# Usage: tools/look-audit/publish.sh <pr-number> <outName> [<name>-<desktop|mobile>[:<screen>]...]
# At most 6 images: the picked ones, or else each capture's first screen in run order. Captures left out are
# described in text.
# Refuses unless local.sh made the run: localhost, its own throwaway database, the demo seed in that same run
# (R91: this repo is public, and QA, previews and production show real people). A guard against accidents, not
# against someone who sets the marker by hand. Needs gh 2.99 or later (`gh pr comment --attach`).
set -euo pipefail

usage='Usage: publish.sh <pr-number> <outName> [<name>-<desktop|mobile>[:<screen>]...]'
pr=${1:?$usage}
name=${2:?$usage}
here=$(cd "$(dirname "$0")" && pwd)
dir="$here/out/$name"
[ -f "$dir/report.json" ] || { echo "No report.json in $dir. Run local.sh first."; exit 1; }
cd "$dir"
marker='<!-- screen-shots -->'

# Checks the run and writes the comment body; prints the images it references, one per line.
images=$(node - "$marker" "${@:3}" <<'EOF'
const fs = require('fs');
const [marker, ...picks] = process.argv.slice(2);
const fail = msg => { console.error(msg); process.exit(1); };
const r = JSON.parse(fs.readFileSync('report.json', 'utf8'));
const host = (() => { try { return new URL(r.baseUrl).hostname; } catch { return ''; } })();
if (!['localhost', '127.0.0.1', '[::1]'].includes(host)) fail(`Refused: the run was against ${r.baseUrl}, not localhost (R91).`);
if (r.seed?.ran !== true) fail('Refused: the demo seed did not run in this run (R91). Capture with local.sh.');
// Seeding adds demo rows; it removes nothing. Only local.sh's own empty database holds demo data alone.
if (!r.throwawayDb) fail('Refused: the run was not on a throwaway database started by local.sh (R91). Capture with local.sh.');

// A reviewer looks at a handful of images; more is noise, not coverage.
const CAP = 6;
const caps = r.pages.map(c => ({ ...c, id: `${c.name}-${c.label}`, screens: c.images.parts?.length ?? 1 }));
const screen = (c, n) => c.images.parts ? c.images.parts[n - 1] : n === 1 ? c.images.full : undefined;
let chosen;
if (picks.length) {
  if (new Set(picks).size > CAP) fail(`Refused: ${new Set(picks).size} images picked; the comment shows at most ${CAP}.`);
  chosen = [...new Set(picks)].map(p => {
    const [id, n = '1'] = p.split(':');
    const c = caps.find(x => x.id === id);
    const file = c && screen(c, Number(n));
    if (!file) fail(`No image ${p}. Pick <capture>[:<screen>] from: ${caps.map(x => `${x.id} (${x.screens})`).join(', ')}.`);
    return { id, file };
  });
} else chosen = caps.slice(0, CAP).map(c => ({ id: c.id, file: screen(c, 1) }));

const shownCaps = new Set(chosen.map(x => x.id)).size;
const body = [marker, '## Screens', '',
  `Local run on seeded demo data, ${r.startedAt.slice(0, 16).replace('T', ' ')} UTC. Desktop 1440px; phone 390px for member pages.` +
  ` ${shownCaps} of ${caps.length} captures shown, at most ${CAP} images; the rest are described. Facts are measurements to check against the image, not verdicts.`, ''];
for (const page of [...new Set(caps.map(p => p.name))]) {
  const pageCaps = caps.filter(p => p.name === page);
  body.push(`### ${page}`, '', `\`${pageCaps[0].route}\` as ${pageCaps[0].persona}`, '');
  for (const c of pageCaps) {
    const files = chosen.filter(x => x.id === c.id).map(x => x.file);
    body.push(`**${c.label}**, HTTP ${c.status}${c.landed !== c.route ? `, landed on \`${c.landed}\`` : ''}, ${c.screens} ${c.screens === 1 ? 'screen' : 'screens'}`, '');
    body.push(files.length
      ? files.map(i => `![${i}](./${i})`).join(' ')
      : `Not shown (${picks.length ? 'not picked' : `over the ${CAP}-image cap`}): \`${c.id}\`, titled "${c.title}", ${c.facts.length} ${c.facts.length === 1 ? 'fact' : 'facts'}.`, '');
    if (c.facts.length) {
      body.push(`<details><summary>${c.facts.length} facts</summary>`, '');
      body.push(...c.facts.slice(0, 12).map(f => `- ${f.rule} ${f.what}: \`${f.el}\`${f.part ? ` (part ${f.part})` : ''}`));
      if (c.facts.length > 12) body.push(`- and ${c.facts.length - 12} more in the run's \`index.md\``);
      body.push('', '</details>', '');
    }
  }
}
let text = body.join('\n');
if (text.length > 60000) text = text.replace(/<details>[\s\S]*?<\/details>\n/g, '') + '\nFacts left out: the comment would be too long. See `index.md`.';
fs.writeFileSync('comment.md', text);
console.log(chosen.map(x => x.file).join('\n'));
EOF
)

repo=$(gh pr view "$pr" --json url -q .url | sed -E 's#https://github.com/([^/]+/[^/]+)/pull/.*#\1#')
attach=()
while IFS= read -r img; do [ -n "$img" ] && attach+=(--attach "./$img"); done <<<"$images"
url=$(gh pr comment "$pr" -R "$repo" --body-file comment.md "${attach[@]}")
echo "$url"

# Replace: delete this marker's earlier comments, keeping the one just posted.
new_id=${url##*issuecomment-}
for id in $(gh api "repos/$repo/issues/$pr/comments" --paginate -q ".[] | select(.body | startswith(\"$marker\")) | .id"); do
  [ "$id" = "$new_id" ] || gh api -X DELETE "repos/$repo/issues/comments/$id" >/dev/null
done
