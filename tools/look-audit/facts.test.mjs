// Facts that once misfired in a screen review (R90). Run with `npm test` from tools/look-audit.
import test from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { collect } from './facts.mjs';

const browser = await chromium.launch();
test.after(() => browser.close());

async function facts(html, { phone = false } = {}) {
  const page = await browser.newPage({ viewport: phone ? { width: 390, height: 844 } : { width: 1440, height: 900 } });
  await page.setContent(`<title>Fixture - Humans</title><main><h1>Fixture</h1>${html}</main>`);
  const measured = await page.evaluate(collect, { phone });
  await page.close();
  return measured.facts.map(f => `${f.rule} ${f.what}`);
}

const disclosure = open => `<details${open ? ' open' : ''}><summary>More filters</summary>
  <label for="from">From</label><input id="from"><input id="bare"><a href="/x">Open the statement</a><a href="/y"><img src="data:," alt="" width="16" height="16"></a></details>`;

test('a closed details is not measured', async () => {
  assert.deepEqual(await facts(disclosure(false)), []);
});

test('an open details is measured', async () => {
  assert.deepEqual(await facts(disclosure(true)), ['R33 no visible label tied to it', 'R82 icon-only control with no accessible name']);
});

test('a label on screen but not tied is named as that', async () => {
  assert.deepEqual(await facts('<div><label>Person</label><input name="userId"></div>'),
    ['R33 label "Person" is on screen but not tied to it (no for)']);
});

const table = headers => `<table><thead><tr>${headers.map(h => `<th><button class="sortable-table-button">${h}</button></th>`).join('')}
  <th>Notes</th></tr></thead><tbody><tr><td>a</td><td>b</td><td>c</td></tr></tbody></table>`;

test('the only sortable column is an R57 fact, not an R80 one', async () => {
  assert.deepEqual(await facts(table(['Name']), { phone: true }), ['R57 the table sorts by this column only']);
});

test('sort buttons with a choice are measured for height', async () => {
  // The height is the browser's default line, so only the rule is pinned.
  assert.deepEqual((await facts(table(['Name', 'Joined']), { phone: true })).map(f => f.slice(0, 3)), ['R80', 'R80']);
});
