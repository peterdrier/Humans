import { test, expect } from '@playwright/test';
import { loginAs, expectBlocked, NAV_SELECTOR } from '../helpers/auth';

const queue = '/Consent/ReviewQueue';

test.describe('Onboarding review access', () => {
  test('US-17.2: Consent Admin sees reviews or the empty queue', async ({ page }) => {
    await loginAs(page, 'consent-admin');
    const response = await page.goto(queue);
    expect(response?.status()).toBe(200);
    expect(new URL(page.url()).pathname).toBe(queue);

    const reviews = page.locator('form[action="/Consent/ReviewQueue/BulkClear"] a[href^="/Consent/ReviewQueue/"]');
    const empty = page.getByText('No humans are waiting for review.', { exact: true });
    await expect(reviews.or(empty).first()).toBeVisible();
  });

  // US-17.3 concerns Shifts Admin alone. A team coordinator is a different persona.
  for (const actor of ['shifts-admin', 'coordinator', 'volunteer'] as const) {
    test(`Consent review denies a signed-in ${actor}`, async ({ page }) => {
      await loginAs(page, actor);
      await expect(page.locator(NAV_SELECTOR).first()).toBeVisible();
      await expectBlocked(page, queue);
      const denied = new URL(page.url());
      expect(denied.pathname).toBe('/Account/AccessDenied');
      expect(denied.searchParams.get('ReturnUrl')).toBe(queue);
      await expect(page.locator('h1.text-danger')).toBeVisible();
    });
  }
});
