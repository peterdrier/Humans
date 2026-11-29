import { test, expect } from '@playwright/test';
import { loginAs, postWithCsrf } from '../helpers/auth';

test.describe('Shifts (25-shift-management)', () => {
  test('US-25.3: browse shifts page loads', async ({ page }) => {
    await loginAs(page, 'volunteer');
    await page.goto('/Shifts');

    // Page loads — may show shifts or "browsing closed" info alert.
    // Both Shifts pages share a page-nav strip whose current link carries
    // aria-current="page"; the h1 is visually hidden, so assert the strip instead.
    const browseLink = page.getByRole('main').getByRole('link', { name: 'Browse Volunteer Options' });
    await expect(browseLink, 'needs an active event with Shift Browsing Open on the target host').toBeVisible();
    await expect(browseLink).toHaveAttribute('aria-current', 'page');
    expect(page.url()).not.toContain('/Error');
  });

  test('US-25.5: My Shifts page loads at /Shifts/Mine', async ({ page }) => {
    await loginAs(page, 'volunteer');
    await page.goto('/Shifts/Mine');

    // See above — assert the current page-nav link, not a heading.
    const mineLink = page.getByRole('main').getByRole('link', { name: /^My Shifts\b/ });
    await expect(mineLink).toBeVisible();
    await expect(mineLink).toHaveAttribute('aria-current', 'page');
  });

  // The shift knobs are edited on the Settings admin page and POSTed here (AdminOnly). The
  // positive case has no E2E persona since #1332; the boundary is the POST.
  test('boundary: volunteer cannot POST /Shifts/Settings', async ({ page }) => {
    await loginAs(page, 'volunteer');
    const response = await postWithCsrf(page, '/Shifts/Settings', 'IsShiftBrowsingOpen=true');
    expect([302, 403]).toContain(response.status());
    if (response.status() === 302) {
      expect(response.headers()['location'] ?? '').toContain('/Account/AccessDenied');
    }
  });
});
