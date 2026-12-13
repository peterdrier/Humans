#!/usr/bin/env bash
# Posts the screenshots of a local.sh run as one comment on a PR; a re-run replaces the earlier comment.
# Usage: tools/look-audit/publish.sh <pr-number> <outName>
# Refuses unless local.sh made the run: localhost, its own throwaway database, the demo seed in that same run
# (R91: this repo is public, and QA, previews and production show real people). A guard against accidents, not
# against someone who sets the marker by hand. Needs gh 2.99 or later (`gh pr comment --attach`).
set -euo pipefail

pr=${1:?Usage: publish.sh <pr-number> <outName>}
name=${2:?Usage: publish.sh <pr-number> <outName>}
here=$(cd "$(dirname "$0")" && pwd)
dir="$here/out/$name"
[ -f "$dir/report.json" ] || { echo "No report.json in $dir. Run local.sh first."; exit 1; }
cd "$dir"
marker='<!-- screen-shots -->'

# Checks the run and writes the comment body; prints the images it references, one per line.
images=$(node - "$marker" <<'EOF'
const fs = require('fs');
const marker = process.argv[2];
const r = JSON.parse(fs.readFileSync('report.json', 'utf8'));
const host = (() => { try { return new URL(r.baseUrl).hostname; } catch { return ''; } })();
if (!['localhost', '127.0.0.1', '[::1]'].includes(host)) { console.error(`Refused: the run was against ${r.baseUrl}, not localhost (R91).`); process.exit(1); }
if (r.seed?.ran !== true) { console.error('Refused: the demo seed did not run in this run (R91). Capture with local.sh.'); process.exit(1); }
// Seeding adds demo rows; it removes nothing. Only local.sh's own empty database holds demo data alone.
if (!r.throwawayDb) { console.error('Refused: the run was not on a throwaway database started by local.sh (R91). Capture with local.sh.'); process.exit(1); }

const MAX = 50; // gh attaches at most 50 files per comment.
const picked = [];
const body = [marker, '## Screens', '',
  `Local run on seeded demo data, ${r.startedAt.slice(0, 16).replace('T', ' ')} UTC. Desktop 1440px; phone 390px for member pages.` +
  ' Tall pages show their first screens and a small whole page. Facts are measurements to check against the image, not verdicts.', ''];
let dropped = 0;
for (const page of [...new Set(r.pages.map(p => p.name))]) {
  const caps = r.pages.filter(p => p.name === page);
  body.push(`### ${page}`, '', `\`${caps[0].route}\` as ${caps[0].persona}`, '');
  for (const c of caps) {
    const imgs = c.images.parts ? [...c.images.parts.slice(0, 2), ...(c.images.parts.length > 2 ? [c.images.small] : [])] : [c.images.full];
    const fit = imgs.slice(0, Math.max(0, MAX - picked.length));
    picked.push(...fit);
    dropped += imgs.length - fit.length;
    body.push(`**${c.label}**, HTTP ${c.status}${c.landed !== c.route ? `, landed on \`${c.landed}\`` : ''}`, '');
    if (fit.length) body.push(fit.map(i => `![${i}](./${i})`).join(' '), '');
    if (c.facts.length) {
      body.push(`<details><summary>${c.facts.length} facts</summary>`, '');
      body.push(...c.facts.slice(0, 12).map(f => `- ${f.rule} ${f.what}: \`${f.el}\`${f.part ? ` (part ${f.part})` : ''}`));
      if (c.facts.length > 12) body.push(`- and ${c.facts.length - 12} more in the run's \`index.md\``);
      body.push('', '</details>', '');
    }
  }
}
if (dropped) body.push(`${dropped} images left out: a comment holds at most ${MAX}.`);
let text = body.join('\n');
if (text.length > 60000) text = text.replace(/<details>[\s\S]*?<\/details>\n/g, '') + '\nFacts left out: the comment would be too long. See `index.md`.';
fs.writeFileSync('comment.md', text);
console.log(picked.join('\n'));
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
