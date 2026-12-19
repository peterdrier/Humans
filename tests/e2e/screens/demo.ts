import { expect, type Browser, type Page, type ViewportSize } from '@playwright/test';
import fs from 'node:fs';

const source = process.env.HUMANS_SCREEN_MANIFEST;
if (!source) throw new Error('Start tools/ScreenHost and set HUMANS_SCREEN_MANIFEST to its JSON file.');
export type Example = {
  action: string;
  template: string | null;
  url: string;
  actor: string;
  audience: 'Public' | 'Restricted';
  file: boolean; // a file or image, never a translated page
};

export const manifest = JSON.parse(fs.readFileSync(source, 'utf8')) as {
  url: string;
  cultures: string[];
  routes: Example[];
  fixture: {
    previousEventId: string;
    seasonId: string;
    eventId: string;
    people: Record<string, string>;
    camp: string;
    team: string;
    teamId: string;
    rotaId: string;
    shiftId: string;
  };
};
if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(manifest.url))
  throw new Error('These scenarios require a disposable ScreenHost on IPv4 loopback.');

export const sizes = {
  desktop: { width: 1440, height: 1000 },
  phone: { width: 390, height: 844 },
};

export async function visit(page: Page, path: string, action: string) {
  // A fragment-only navigation returns no HTTP response, including after a form redirect.
  if (page.url().split('#')[0] === new URL(path, manifest.url).href.split('#')[0])
    await page.goto('about:blank');
  const response = await page.goto(path, { waitUntil: 'domcontentloaded' });
  expect(response?.request().redirectedFrom(), path).toBeNull();
  expect(response?.status(), path).toBe(200);
  expect(new URL(page.url()).pathname, path).toBe(new URL(path, manifest.url).pathname);
  expect(response?.headers()['content-type']).toContain('text/html');
  expect(response?.headers()['x-screen-action'], path).toBe(action);
  expect(response?.headers()['x-screen-result'], path).toMatch(/^(Partial)?ViewResult$/);
  return response!;
}

export async function actor(browser: Browser, slug: string, viewport: ViewportSize) {
  const context = await browser.newContext({
    baseURL: manifest.url, serviceWorkers: 'block', locale: 'en-US', viewport,
    reducedMotion: 'reduce',
    isMobile: viewport.width === sizes.phone.width, hasTouch: viewport.width === sizes.phone.width,
  });
  await context.route('**/*', route =>
    new URL(route.request().url()).origin === manifest.url ? route.continue() : route.abort());
  await context.addCookies([{ name: 'cookieConsent', value: 'accepted', url: manifest.url }]);
  const page = await context.newPage();
  if (slug !== 'anonymous') {
    const login = await page.request.get('/dev/login/' + slug, { maxRedirects: 0 });
    expect(login.status(), slug).toBe(302);
    const home = await page.goto('/', { waitUntil: 'domcontentloaded' });
    expect(new URL(page.url()).pathname, slug).not.toMatch(/\/Account\/|\/Gdpr\/|\/OnboardingWidget/);
    const id = home?.headers()['x-screen-actor'];
    expect(id, slug).toMatch(/^[a-f0-9-]{36}$/);
    if (slug in manifest.fixture.people) expect(id).toBe(manifest.fixture.people[slug]);
  }
  return page;
}

export async function language(page: Page, culture: string) {
  const token = page.locator('input[name="__RequestVerificationToken"]').first();
  const response = await page.request.post('/Language/SetLanguage', {
    form: { __RequestVerificationToken: await token.inputValue(), culture, returnUrl: '/' },
    maxRedirects: 0,
  });
  expect(response.status(), culture).toBe(302);
}

export async function capture(page: Page, file: string, fullPage = false) {
  const width = await page.evaluate(() => ({
    document: document.documentElement.scrollWidth,
    viewport: document.documentElement.clientWidth,
  }));
  await page.screenshot({ path: file, animations: 'disabled', fullPage });
  expect(width.document, file).toBeLessThanOrEqual(width.viewport + 1);
}
