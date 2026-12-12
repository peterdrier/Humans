import { test, expect } from '@playwright/test';
import { loginAs, expectBlocked } from '../helpers/auth';

// No full-Admin persona here — see helpers/auth.ts. /Admin is AnyAdminRole, so Board
// reaches the dashboard; the AdminOnly pages this file used to cover (/Google/SyncSettings,
// /Debug/Configuration) are covered in-process by GooglePageRenderTests and
// DebugPageRenderTests.
test.describe('Admin (09-administration)', () => {
  test('US-9.1: admin dashboard loads with metrics cards', async ({ page }) => {
    await loginAs(page, 'board');
    await page.goto('/Admin');

    await expect(page.locator('h1, h2').first()).toBeVisible();
    expect(page.url()).toContain('/Admin');
    await expect(page.locator('.alert-danger')).not.toBeVisible();
  });

  test('boundary: volunteer cannot access /Admin', async ({ page }) => {
    // Post #349 /Admin is gated by AnyAdminRole (composite of 12 admin-shaped
    // roles, including Board), so Board members reach the dashboard. Volunteer
    // is the closest non-admin role and the right boundary check.
    await loginAs(page, 'volunteer');
    await expectBlocked(page, '/Admin');
  });

  test('the Audit action header reverses the registry order on the first click', async ({ page }) => {
    await loginAs(page, 'board');
    await page.goto('/Audit/Actions');

    const header = page.getByRole('columnheader', { name: 'Action', exact: true });
    const actions = page.locator('tbody td:first-child code');
    await expect(header).toHaveAttribute('aria-sort', 'ascending');
    const initial = await actions.allTextContents();
    expect(initial.length).toBeGreaterThan(1);
    await header.getByRole('button').click();
    await expect(header).toHaveAttribute('aria-sort', 'descending');
    expect(await actions.allTextContents()).toEqual([...initial].reverse());
    await header.getByRole('button').click();
    expect(await actions.allTextContents()).toEqual(initial);
  });
});

test('audit time sorts by the instant even when a retention badge is shown', async ({ page }) => {
  await loginAs(page, 'volunteer');
  await page.goto('/Development/Components');

  const table = page.locator('table').filter({ hasText: 'Sample calendar event created' });
  await expect(table.locator('th[aria-sort="descending"]')).toContainText('When');
  const when = table.locator('tbody td').first();
  await expect(when.locator('.badge')).toBeVisible();
  await expect(when).toHaveAttribute('data-sort-value', String(Date.UTC(2026, 5, 1, 12)));
});

test('phone cards make room for a wrapped label even with an empty value', async ({ page }) => {
  await loginAs(page, 'volunteer');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/Development/Components#wg-tables');

  const row = page.locator('#wg-card-table tbody tr').first();
  const cell = row.locator('td[data-phone="key"]').first();
  const sizes = await cell.evaluate(td => {
    td.dataset.label = 'Verantwortliches Team der Abteilung';
    td.textContent = '';
    const label = getComputedStyle(td, '::before');
    return { cell: td.clientHeight, label: parseFloat(label.height), line: parseFloat(label.lineHeight) };
  });
  expect(sizes.label).toBeGreaterThan(sizes.line);
  expect(sizes.cell).toBeGreaterThanOrEqual(sizes.label);

  const detail = row.locator('td[data-phone="detail"]').first();
  const toggle = row.locator('.table-detail-toggle button');
  await expect(detail).toBeHidden();
  await toggle.click();
  await expect(detail).toBeVisible();
});
