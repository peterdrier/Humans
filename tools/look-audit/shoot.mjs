// Screenshots named pages at desktop and phone width, with measured facts, for looking at a change.
// Usage: LOOK_AUDIT_BASE_URL=http://localhost:<port> node shoot.mjs [--seed] <outName> <persona|anon> <name=/path>... [<persona> <name=/path>...]
// Signs in through /dev/login/<persona> (previews and local Development only). Writes out/<outName>/.
// --seed signs in as admin and runs the demo, budget and camp-role seeds first (localhost only).
import { createRequire } from 'node:module';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { PNG } from 'pngjs';
import { collect } from './facts.mjs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');
const axeSource = fs.readFileSync(require.resolve('axe-core/axe.min.js'), 'utf8');

const BASE = (process.env.LOOK_AUDIT_BASE_URL || 'http://localhost:5080').replace(/\/$/, '');
const SEED = '/Development/Seed';
const args = process.argv.slice(2);
const seed = args[0] === '--seed' && args.shift();
const [outName, ...rest] = args;
// A word without "=" starts a persona's group of pages.
const jobs = [];
let bad = false;
for (const arg of rest) {
  if (!arg.includes('=')) jobs.push({ persona: arg, pages: [] });
  else if (/^[^=/]+=\//.test(arg) && jobs.length) jobs.at(-1).pages.push({ name: arg.slice(0, arg.indexOf('=')), route: arg.slice(arg.indexOf('=') + 1) });
  else bad = true;
}
const names = jobs.flatMap(j => j.pages.map(p => p.name));
// The output folder is emptied first, so its name is one plain folder name: never a path, never "..".
if (bad || !/^[A-Za-z0-9][A-Za-z0-9_-]*$/.test(outName ?? '') || jobs.length === 0 || jobs.some(j => j.pages.length === 0) || new Set(names).size !== names.length) {
  console.error('Usage: node shoot.mjs [--seed] <outName> <persona|anon> <name=/path>... [<persona> <name=/path>...]  (names unique)');
  process.exit(1);
}
const local = ['localhost', '127.0.0.1', '[::1]'].includes(new URL(BASE).hostname);
if (seed && !local) {
  console.error('--seed only runs against localhost: it writes demo rows.');
  process.exit(1);
}
const out = path.join(path.dirname(fileURLToPath(import.meta.url)), 'out', outName);
fs.rmSync(out, { recursive: true, force: true });
fs.mkdirSync(out, { recursive: true });

const browser = await chromium.launch();
// local.sh names the Postgres container it started for this run; publish.sh needs it (R91).
const report = { baseUrl: BASE, throwawayDb: process.env.LOOK_AUDIT_THROWAWAY_DB || null, startedAt: new Date().toISOString(), seed: { ran: false }, pages: [] };
if (seed) report.seed = await runSeeds();

const WIDTHS = [[1440, 900, 'desktop'], [390, 844, 'mobile']];
for (const { persona, pages } of jobs) {
  const adminShell = new Set();
  for (const [width, height, label] of WIDTHS) {
    // Same contexts as capture.mjs, so these shots compare with the audit's anchors.
    const mobile = label === 'mobile';
    const context = await browser.newContext({ viewport: { width, height }, deviceScaleFactor: 1, isMobile: mobile, hasTouch: mobile });
    const page = await context.newPage();
    if (persona !== 'anon') await page.goto(`${BASE}/dev/login/${persona}`, { waitUntil: 'load' });
    for (const { name, route } of pages) {
      // Admin-shell pages are desktop only (R16, R89).
      if (mobile && adminShell.has(name)) continue;
      const response = await page.goto(BASE + route, { waitUntil: 'load' });
      // A page that never goes idle (polling, long-lived requests) is still shot.
      await page.waitForLoadState('networkidle', { timeout: 30000 }).catch(() => {});
      await acceptCookies(page);
      const stem = `${name}-${label}`;
      await page.screenshot({ path: path.join(out, `${stem}-fold.png`) });
      await page.screenshot({ path: path.join(out, `${stem}.png`), fullPage: true });
      const images = { fold: `${stem}-fold.png`, full: `${stem}.png`, ...split(stem, height) };
      await page.evaluate(axeSource);
      const axe = await page.evaluate(async () => {
        const top = target => {
          try { const e = document.querySelector(target.join(' ')); return e ? Math.round(e.getBoundingClientRect().top + scrollY) : null; } catch { return null; }
        };
        return (await window.axe.run()).violations
          .filter(v => v.impact === 'serious' || v.impact === 'critical')
          .map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.length, targets: v.nodes.slice(0, 10).map(n => ({ el: n.target.join(' '), html: n.html.slice(0, 120), data: n.any[0]?.data, y: top(n.target) })) }));
      });
      const measured = await page.evaluate(collect, { phone: mobile });
      if (measured.adminShell) adminShell.add(name);
      // Which screen-high part a fact sits in, so a reviewer opens the right image.
      const facts = [...measured.facts, ...contrastFacts(axe)]
        .map(f => ({ ...f, part: images.parts && f.y != null && f.y < images.parts.length * height ? Math.floor(f.y / height) + 1 : null }));
      report.pages.push({ name, persona, route, label, status: response?.status(), landed: page.url().replace(BASE, ''), title: measured.title, adminShell: measured.adminShell, overflow: measured.overflow, images, facts, axe });
    }
    await context.close();
  }
}
await browser.close();
fs.writeFileSync(path.join(out, 'report.json'), JSON.stringify(report, null, 1));
fs.writeFileSync(path.join(out, 'index.md'), indexMarkdown(report));
for (const r of report.pages) console.log(r.name, r.label, r.status, r.landed, 'overflow', r.overflow, 'facts', r.facts.length);
console.log(`Wrote ${out}`);

// Budget and camp roles are separate seeds. Shifts and tasks need an active event, which a fresh database lacks.
async function runSeeds() {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  await page.goto(`${BASE}/dev/login/admin`, { waitUntil: 'load' });
  let demo = await runDemo(page);
  let event = null;
  if (demo.some(l => l.includes('no active event'))) {
    event = await createEvent(page);
    demo = await runDemo(page);
  }
  const single = { event };
  for (const what of ['budget', 'camp-roles']) {
    await page.goto(`${BASE}${SEED}`, { waitUntil: 'load' });
    await page.locator(`form[action="${SEED}/${what}"] button`).click();
    await page.waitForLoadState('load');
    single[what] = (await page.locator('.alert').allTextContents()).map(t => t.trim()).filter(Boolean);
  }
  await context.close();
  console.log('Seeded:', demo.join(' | '));
  return { ran: true, at: new Date().toISOString(), demo, ...single };
}

// The demo build runs as a background job; wait for its report.
async function runDemo(page) {
  await page.goto(`${BASE}${SEED}`, { waitUntil: 'load' });
  await page.locator(`form[action="${SEED}/demo"]:not(:has(input[name=reset])) button`).click();
  await page.waitForLoadState('load');
  const deadline = Date.now() + 15 * 60 * 1000;
  while (await page.getByText('Running. Reload for progress.').count()) {
    if (Date.now() > deadline) throw new Error('Demo seed still running after 15 minutes.');
    await page.waitForTimeout(3000);
    await page.reload({ waitUntil: 'load' });
  }
  const lines = await page.locator('.card-body li').allTextContents();
  // The runner's last line is "Generation N is up to date" only when every story told; a refusal, a failed job
  // or a story that threw ("Stopped here.") ends without it.
  if (!lines.some(l => /^Generation \d+ is up to date/.test(l.trim()))) throw new Error(`Demo seed did not finish: ${lines.join(' | ')}`);
  return lines;
}

// An active event whose gate opens in 60 days, through the admin's own Settings form.
async function createEvent(page) {
  await page.goto(`${BASE}/Settings#event`, { waitUntil: 'load' });
  const form = page.locator('form:has(input[name=EventName])').first();
  const gate = new Date(Date.now() + 60 * 864e5).toISOString().slice(0, 10);
  await form.locator('input[name=EventName]').fill('Demo Event');
  await form.locator('input[name=GateOpeningDate]').fill(gate);
  await form.locator('input[name=IsActive][type=checkbox]').check();
  await form.locator('button[type=submit]').click();
  await page.waitForLoadState('load');
  const said = (await page.locator('.alert').allTextContents()).map(t => t.trim()).filter(Boolean);
  if (!said.some(t => t.includes('saved'))) throw new Error(`Creating the demo event failed: ${said.join(' | ')}`);
  // Volunteers see the demo rotas only while shift browsing is open. The form sits in a hidden tab.
  await page.goto(`${BASE}/Settings`, { waitUntil: 'load' });
  await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.evaluate(() => {
    const f = document.querySelector('form:has(input[name=IsShiftBrowsingOpen])');
    f.querySelector('input[name=IsShiftBrowsingOpen][type=checkbox]').checked = true;
    f.requestSubmit();
  })]);
  return { name: 'Demo Event', gate, said, shiftBrowsing: (await page.locator('.alert').allTextContents()).map(t => t.trim()).filter(Boolean) };
}

async function acceptCookies(page) {
  const accept = page.locator('#cookieAcceptBtn');
  if (await accept.isVisible().catch(() => false)) await accept.click().catch(() => {});
}

// A page taller than a screen and a half is also saved as screen-high parts plus one small whole-page image.
function split(stem, screen) {
  const full = PNG.sync.read(fs.readFileSync(path.join(out, `${stem}.png`)));
  if (full.height <= screen * 1.5) return {};
  const parts = [];
  const count = Math.min(Math.ceil(full.height / screen), 12);
  for (let i = 0; i < count; i++) {
    const y = i * screen;
    const part = new PNG({ width: full.width, height: Math.min(screen, full.height - y) });
    PNG.bitblt(full, part, 0, y, full.width, part.height, 0, 0);
    const file = `${stem}-part${String(i + 1).padStart(2, '0')}.png`;
    fs.writeFileSync(path.join(out, file), PNG.sync.write(part));
    parts.push(file);
  }
  const small = `${stem}-small.png`;
  fs.writeFileSync(path.join(out, small), PNG.sync.write(shrink(full, Math.ceil(Math.max(full.width / 480, full.height / 2400)))));
  return { parts, small, partsCut: Math.ceil(full.height / screen) > count };
}

// Box filter by a whole factor.
function shrink(src, f) {
  const dst = new PNG({ width: Math.floor(src.width / f), height: Math.floor(src.height / f) });
  for (let y = 0; y < dst.height; y++) for (let x = 0; x < dst.width; x++) {
    const sum = [0, 0, 0, 0];
    for (let dy = 0; dy < f; dy++) for (let dx = 0; dx < f; dx++) {
      const i = ((y * f + dy) * src.width + x * f + dx) * 4;
      for (let c = 0; c < 4; c++) sum[c] += src.data[i + c];
    }
    for (let c = 0; c < 4; c++) dst.data[(y * dst.width + x) * 4 + c] = Math.round(sum[c] / (f * f));
  }
  return dst;
}

function contrastFacts(axe) {
  const v = axe.find(a => a.id === 'color-contrast');
  return v ? v.targets.map(t => ({ rule: 'R77', what: `contrast ${t.data?.contrastRatio}:1, needs ${t.data?.expectedContrastRatio ?? '4.5:1'} (${t.data?.fgColor} on ${t.data?.bgColor}, axe)`, el: t.el, text: t.html, y: t.y })) : [];
}

function indexMarkdown(r) {
  const lines = [`# Screens`, '', `Base URL ${r.baseUrl}, started ${r.startedAt}. Demo seed: ${r.seed.ran ? 'ran in this run' : 'not run'}.`, ''];
  const total = r.pages.reduce((n, p) => n + p.facts.length, 0);
  lines.push(`${new Set(r.pages.map(p => p.name)).size} pages, ${r.pages.length} captures, ${total} facts. Facts are measurements, not verdicts: check each against the image.`, '');
  for (const name of [...new Set(r.pages.map(p => p.name))]) {
    const caps = r.pages.filter(p => p.name === name);
    lines.push(`## ${name}`, '', `\`${caps[0].route}\` as ${caps[0].persona}${caps[0].adminShell ? ', admin shell (desktop only)' : ''}. Title: "${caps[0].title}".`, '');
    for (const c of caps) {
      const landed = c.landed !== c.route ? `, landed on \`${c.landed}\`` : '';
      lines.push(`### ${c.label}: HTTP ${c.status}${landed}`, '');
      const imgs = c.images.parts ? [...c.images.parts, c.images.small] : [c.images.full];
      lines.push(imgs.map(i => `![${i}](${i})`).join(' '), '');
      if (c.images.partsCut) lines.push(`Parts stop at 12 screens; \`${c.images.full}\` is the whole page.`, '');
      if (!c.facts.length) lines.push('- No facts.');
      for (const rule of [...new Set(c.facts.map(f => f.rule))]) {
        const of = c.facts.filter(f => f.rule === rule);
        lines.push(...of.slice(0, 8).map(f => `- ${f.rule} ${f.what}: \`${f.el}\`${f.text ? ` "${f.text.replace(/\s+/g, ' ').slice(0, 80)}"` : ''}${f.part ? ` (part ${f.part})` : ''}`));
        if (of.length > 8) lines.push(`- ${rule}: ${of.length - 8} more like these in report.json`);
      }
      lines.push('');
    }
  }
  return lines.join('\n');
}
