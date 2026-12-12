import { test, expect, type Page } from '@playwright/test';
import { loginAs, expectBlocked, postWithCsrf } from '../helpers/auth';

// The container screens are keyed by event id, and QA's active event moves. Read it off the
// landing page's map, which every member sees, rather than hard-coding it, so the spec
// follows the season instead of being edited every rollover.
async function activeEventId(page: Page): Promise<string> {
  await page.goto('/CityPlanning');
  const eventId = await page.locator('#map[data-event-id]').getAttribute('data-event-id');
  expect(eventId, '/CityPlanning should render the active event id on its map').toBeTruthy();
  return eventId!;
}

test.describe('City Planning (38-city-planning)', () => {
  test.describe('view access', () => {
    test('volunteer can view /CityPlanning', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning');

      expect(page.url()).toContain('/CityPlanning');
      await expect(page.locator('#map-page, #map').first(), 'needs an active event on the target host').toBeVisible();
    });

    // #map alone would also match /CityPlanning's own map, and the re-executed error
    // view would match neither — data-user-camp-season-id is rendered only by BarrioMap.
    test('volunteer can view /CityPlanning/BarrioMap', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning/BarrioMap');

      expect(page.url()).toContain('/CityPlanning/BarrioMap');
      await expect(page.locator('#map[data-user-camp-season-id]')).toBeVisible();
    });
  });

  test.describe('container screens — positive', () => {
    test('city-planning team member can view the container map', async ({ page }) => {
      await loginAs(page, 'city-planning');
      const eventId = await activeEventId(page);
      await expect(page.locator(`a[href*="/CityPlanning/ContainerMap/${eventId}"]`).first(),
        'a map admin should see the container-map link on /CityPlanning').toBeVisible();
      await page.goto(`/CityPlanning/ContainerMap/${eventId}`);

      expect(page.url()).toContain(`/CityPlanning/ContainerMap/${eventId}`);
      await expect(page.locator('#container-sidebar')).toBeVisible();
    });

    test('city-planning team member can view the org container list', async ({ page }) => {
      await loginAs(page, 'city-planning');
      const eventId = await activeEventId(page);
      await page.goto(`/CityPlanning/BarrioMap/Admin/Containers/${eventId}`);

      expect(page.url()).toContain(`/CityPlanning/BarrioMap/Admin/Containers/${eventId}`);
      await expect(page.locator('a[href*="/CityPlanning/ContainerMap/"]').first()).toBeVisible();
    });
  });

  test.describe('container screens — boundary', () => {
    // An unknown event id 404s before the guards, so the deny path needs the real one.
    test('volunteer cannot access the container map', async ({ page }) => {
      await loginAs(page, 'volunteer');
      const eventId = await activeEventId(page);
      await expectBlocked(page, `/CityPlanning/ContainerMap/${eventId}`);
    });

    test('volunteer cannot access the org container list', async ({ page }) => {
      await loginAs(page, 'volunteer');
      const eventId = await activeEventId(page);
      await expectBlocked(page, `/CityPlanning/BarrioMap/Admin/Containers/${eventId}`);
    });
  });

  test.describe('admin access — positive', () => {
    // Assert an admin-page-specific control, not just a heading. The app uses
    // UseStatusCodePagesWithReExecute("/Home/Error/{0}"), which renders
    // Views/Home/Error.cshtml *at the original URL* — and that view has its own
    // h1 + h2. So `url contains ...` + `h1, h2` visible would still pass on a
    // 403/404/500, which is exactly the vacuous behaviour the route correction
    // was meant to remove. The admin forms only exist on the real admin page.
    const adminForm = 'form[action*="/CityPlanning/BarrioMap/Admin/"]';

    test('camps-admin can access /CityPlanning/BarrioMap/Admin', async ({ page }) => {
      await loginAs(page, 'camps-admin');
      await page.goto('/CityPlanning/BarrioMap/Admin');

      expect(page.url()).toContain('/CityPlanning/BarrioMap/Admin');
      await expect(page.locator(adminForm).first()).toBeVisible();
    });

    test('city-planning team member can access /CityPlanning/BarrioMap/Admin', async ({ page }) => {
      await loginAs(page, 'city-planning');
      await page.goto('/CityPlanning/BarrioMap/Admin');

      expect(page.url()).toContain('/CityPlanning/BarrioMap/Admin');
      await expect(page.locator(adminForm).first()).toBeVisible();
    });
  });

  test.describe('admin access — boundary', () => {
    test('volunteer cannot access /CityPlanning/BarrioMap/Admin', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await expectBlocked(page, '/CityPlanning/BarrioMap/Admin');
    });

    test('board member cannot access /CityPlanning/BarrioMap/Admin', async ({ page }) => {
      await loginAs(page, 'board');
      await expectBlocked(page, '/CityPlanning/BarrioMap/Admin');
    });
  });

  test.describe('admin POST actions — boundary', () => {
    test('volunteer cannot POST OpenPlacement', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning');
      const response = await postWithCsrf(page, '/CityPlanning/BarrioMap/Admin/OpenPlacement', '');
      expect([302, 403]).toContain(response.status());
      // If 302, it should NOT redirect to the admin page (should be access denied or home)
      if (response.status() === 302) {
        const location = response.headers()['location'] ?? '';
        expect(location).not.toContain('/CityPlanning/BarrioMap/Admin');
      }
    });

    test('volunteer cannot POST ClosePlacement', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning');
      const response = await postWithCsrf(page, '/CityPlanning/BarrioMap/Admin/ClosePlacement', '');
      expect([302, 403]).toContain(response.status());
    });

    test('volunteer cannot POST UploadLimitZone', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning');
      const response = await postWithCsrf(page, '/CityPlanning/BarrioMap/Admin/UploadLimitZone', '');
      expect([302, 403]).toContain(response.status());
    });

    test('volunteer cannot POST UploadOfficialZones', async ({ page }) => {
      await loginAs(page, 'volunteer');
      await page.goto('/CityPlanning');
      const response = await postWithCsrf(page, '/CityPlanning/BarrioMap/Admin/UploadOfficialZones', '');
      expect([302, 403]).toContain(response.status());
    });

    test('board member cannot POST OpenPlacement', async ({ page }) => {
      await loginAs(page, 'board');
      await page.goto('/CityPlanning');
      const response = await postWithCsrf(page, '/CityPlanning/BarrioMap/Admin/OpenPlacement', '');
      expect([302, 403]).toContain(response.status());
    });
  });

  test.describe('API auth — boundary', () => {
    test('volunteer cannot access export endpoint', async ({ page }) => {
      await loginAs(page, 'volunteer');
      const response = await page.request.get('/api/city-planning/export.geojson');
      expect([401, 403]).toContain(response.status());
    });
  });
});
