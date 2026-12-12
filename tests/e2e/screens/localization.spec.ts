import fs from 'node:fs';
import { test, expect } from '@playwright/test';
import { actor, capture, language, manifest, sizes, visit } from './demo';

// The six December findings include content behind the help button. Compare what is visible
// once the dialogue opens. The maintenance report should keep working as translations land.
const pages = [
  ['/Barrios', 'Camp/Index', 'Camps'],
  ['/Camps', 'Camp/Index', 'Camps'],
  ['/Governance', 'Governance/Index', 'Governance'],
  ['/Profile/Me', 'Profile/Me', 'Profile'],
  ['/Teams', 'Team/Index', 'Teams'],
  ['/Users/Me', 'Profile/UsersMe', 'Profile'],
];

test('Section help in the December sweep across supported languages', async ({ browser }, info) => {
  const page = await actor(browser, 'volunteer', sizes.desktop);
  const rows = [];
  try {
    for (const culture of manifest.cultures) {
      await page.goto('/Camps', { waitUntil: 'domcontentloaded' });
      await language(page, culture);
      for (const [path, action, section] of pages) {
        const response = await visit(page, path, action);
        expect(response.headers()['x-screen-actor']).toBe(manifest.fixture.people.volunteer);
        await expect(page.locator('html')).toHaveAttribute('lang', culture);
        const id = '#sectionHelp-' + section;
        const open = page.locator('button[data-bs-target="' + id + '"]');
        await open.click();
        await expect(page.locator(id)).toBeVisible();
        const guide = page.locator(id + '-guide .section-help-content');
        const guideTitle = (await guide.isVisible()) ? (await guide.innerText()).split('\n')[0] : null;
        if (culture === 'es' && path === '/Barrios' && guideTitle)
          await capture(page, info.outputPath('es-camp-help.png'));
        const switcher = page.locator(id + '-matrix-tab');
        if (await switcher.isVisible()) await switcher.click();
        const table = page.locator(id + '-matrix table');
        await expect(table).toBeVisible();
        const labels = await table.locator('tbody tr td:first-child').allInnerTexts();
        expect(labels.length).toBeGreaterThan(0);
        const column = (await table.locator('thead th').first().innerText()).trim();
        rows.push({ path, culture, section, guideTitle, button: await open.getAttribute('title'), column, labels });
        if (culture === 'es' && ['/Barrios', '/Teams', '/Governance', '/Profile/Me'].includes(path))
          await capture(page, info.outputPath('es-' + section.toLowerCase() + '-matrix.png'));
      }
    }
    expect(rows.length).toBe(pages.length * manifest.cultures.length);
  } finally {
    fs.writeFileSync(info.outputPath('section-help.json'), JSON.stringify(rows, null, 2));
    await page.goto('/Camps', { waitUntil: 'domcontentloaded' });
    await language(page, 'en');
    await page.context().close();
  }
});
