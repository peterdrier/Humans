import { test, expect, type Page } from '@playwright/test';
import fs from 'node:fs';
import { actor, capture, manifest, sizes, visit } from './demo';

const queue = '/Consent/ReviewQueue';
const detail = queue + '/' + manifest.fixture.people.volunteer;

async function denied(page: Page, path: string, slug: string) {
  const response = await page.goto(path, { waitUntil: 'domcontentloaded' });
  const denied = new URL(page.url());
  expect(denied.pathname).toBe('/Account/AccessDenied');
  expect(denied.searchParams.get('ReturnUrl')).toBe(path);
  const from = response?.request().redirectedFrom();
  expect(from?.url()).toBe(manifest.url + path);
  expect((await from!.response())?.status()).toBe(302);
  expect(response?.headers()['x-screen-actor']).toBe(manifest.fixture.people[slug]);
  expect(response?.headers()['x-screen-action']).toBe('Account/AccessDenied');
  await expect(page.locator('h1.text-danger')).toHaveText('Access Denied');
  await expect(page.locator('form[action^="/Consent/ReviewQueue/"]')).toHaveCount(0);
}

test('Consent Admin queue and review actions are distinct from Shifts Admin access', async ({ browser }, info) => {
  const reviewer = await actor(browser, 'consent-admin', sizes.desktop);
  const helper = await actor(browser, 'shifts-admin', sizes.desktop);
  try {
    await visit(reviewer, queue, 'ConsentReviewQueue/Index');
    const empty = reviewer.getByText('No humans are waiting for review.', { exact: true });
    const row = reviewer.locator('form[action="/Consent/ReviewQueue/BulkClear"] a[href^="/Consent/ReviewQueue/"]');
    await expect(empty.or(row).first()).toBeVisible();
    await capture(reviewer, info.outputPath('consent-queue.png'));

    await visit(reviewer, detail, 'ConsentReviewQueue/Detail');
    for (const decision of ['Clear', 'Flag', 'Reject'])
      await expect(reviewer.locator('form[action="' + detail + '/' + decision + '"] button[type=submit]')).toBeVisible();
    await capture(reviewer, info.outputPath('consent-detail.png'), true);
    await denied(helper, queue, 'shifts-admin');
    await capture(helper, info.outputPath('shifts-denied.png'));

    // Record the old test's three observations without using them as authorization evidence.
    const observation = {
      requested: queue, landed: new URL(helper.url()).pathname,
      heading: await helper.locator('h1, h2').first().innerText(),
      headingVisible: await helper.locator('h1, h2').first().isVisible(),
      clearVisible: await helper.getByRole('button', { name: /Clear/i }).isVisible(),
      flagVisible: await helper.getByRole('button', { name: /Flag/i }).isVisible(),
      actualQueue: await empty.isVisible() ? 'empty' : 'reviews',
    };
    fs.writeFileSync(info.outputPath('consent.json'), JSON.stringify(observation, null, 2));
    await denied(helper, detail, 'shifts-admin');

    const path = '/Teams/' + manifest.fixture.team + '/Shifts';
    await visit(helper, path, 'ShiftAdmin/Index');
    await expect(helper.getByText('Screen Test Rota', { exact: false }).first()).toBeVisible();
    await capture(helper, info.outputPath('shifts-rota.png'));
  } finally {
    await reviewer.context().close();
    await helper.context().close();
  }
});

test('A member can open a personal draft. A different member cannot read it', async ({ browser }) => {
  const route = manifest.routes.find(r => r.action === 'Expenses/Detail')!;
  const author = await actor(browser, 'volunteer', sizes.desktop);
  const other = await actor(browser, 'coordinator', sizes.desktop);
  try {
    await visit(author, route.url, route.action);
    await expect(author.locator('main')).toContainText('Screen invoice');
    const response = await other.goto(route.url);
    expect(response?.headers()['x-screen-actor']).toBe(manifest.fixture.people.coordinator);
    // The expense controller currently catches AccessDeniedException and returns to the list.
    const from = response?.request().redirectedFrom();
    expect(from?.url()).toBe(manifest.url + route.url);
    expect((await from!.response())?.status()).toBe(302);
    expect(new URL(other.url()).pathname).toBe('/Expenses');
    expect(response?.headers()['x-screen-action']).toBe('Expenses/Index');
    await expect(other.getByText('Failed to load the expense report.', { exact: true })).toBeVisible();
    await expect(other.locator('body')).not.toContainText('Screen invoice');
  } finally {
    await author.context().close();
    await other.context().close();
  }
});
