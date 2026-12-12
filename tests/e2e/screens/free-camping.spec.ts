import fs from 'node:fs';
import { test, expect, type Locator, type Page } from '@playwright/test';
import { actor, capture, language, manifest, sizes, visit } from './demo';
import { postWithCsrf } from '../helpers/auth';

const { eventId, previousEventId, seasonId, people, camp } = manifest.fixture;
const guide = '/FreeCamping';
const water = 'https://water.example.invalid/signup';
const map = 'https://map.example.invalid/field';
const tip = 'Bring a reusable bottle. Meet at the blue flag.';
const directory = 'Meet other free campers';
const empty = 'No free campers are sharing their plans with you yet.';

async function focus(target: Locator) {
  await expect(target).toBeVisible();
  await target.evaluate(el => el.scrollIntoView({ block: 'center', behavior: 'instant' }));
  await expect(target).toBeInViewport({ ratio: 0.9 });
}

async function resources(admin: Page, enabled: boolean) {
  await visit(admin, '/Settings#free-camping', 'Settings/Index');
  const form = admin.locator('form[action="/FreeCamping/Settings/' + eventId + '"]');
  await expect(form).toBeVisible();
  await form.locator('[name=freeWaterUrl]').fill(enabled ? water : '');
  await form.locator('[name=freeCampingMapUrl]').fill(enabled ? map : '');
  await form.locator('[name=freeCampingGuide]').fill(enabled ? tip : '');
  await form.getByRole('button', { name: 'Save Free Camping settings' }).click();
  await expect(admin).toHaveURL(manifest.url + '/Settings#free-camping');
  await expect(form.locator('[name=freeWaterUrl]')).toHaveValue(enabled ? water : '');
}

async function editor(page: Page) {
  await visit(page, '/Profile/Me#camping-plans', 'Profile/Me');
  const card = page.locator('#camping-plans');
  await expect(card).toContainText('Screen Test Burn');
  const form = card.locator('form[action="/FreeCamping/Plan"]');
  if (!(await form.isVisible())) await card.locator('summary').click();
  await expect(form).toBeVisible();
  await expect(form.locator('[name=eventSettingsId]')).toHaveValue(eventId);
  return form;
}

async function declare(page: Page, choice: 'Free' | 'Named' | 'Decline',
                       audience: 'Private' | 'Group' | 'Everyone' = 'Private', screenshot?: string) {
  const form = await editor(page);
  await form.locator('#camping-choice-' + choice).check();
  if (choice === 'Named') await form.locator('#camping-camp').selectOption({ label: 'Barrio 1' });
  if (choice === 'Decline') {
    await expect(form.locator('[data-camping-visibility]')).toBeHidden();
  } else {
    await form.locator('#camping-visibility-' + audience).check();
  }
  if (screenshot) {
    await focus(page.locator('#camping-plans'));
    await capture(page, screenshot);
  }
  await form.locator('button[type=submit]').click();
  await expect(page).toHaveURL(manifest.url + '/Profile/Me#camping-plans');
  await expect(page.locator('#camping-plans [role=status]')).toHaveText('Camping plans saved.');
  await expect(form.locator('#camping-choice-' + choice)).toBeChecked();
  if (choice !== 'Decline')
    await expect(form.locator('#camping-visibility-' + audience)).toBeChecked();
}

async function listings(page: Page, name: string, shown: boolean) {
  await visit(page, guide, 'FreeCamping/Index');
  const section = page.locator('section').filter({ has: page.getByRole('heading', { name: directory }) });
  await expect(section).toBeVisible();
  if (shown) {
    await expect(section.locator('li').filter({ hasText: name })).toBeVisible();
    await expect(section).not.toContainText(empty);
  } else {
    await expect(section.locator('li').filter({ hasText: name })).toHaveCount(0);
    await expect(section).toContainText(empty);
  }
}

async function popover(page: Page, slug: string, label?: string) {
  await visit(page, '/Profile/' + people[slug] + '/Popover', 'ProfileView/Popover');
  const icon = page.locator('i.fa-campground');
  if (label) await expect(icon.locator('..')).toContainText(label);
  else await expect(icon).toHaveCount(0);
}

for (const [size, viewport] of Object.entries(sizes)) {
  test(`Free camping, audience and withdrawal on ${size}`, async ({ browser }, info) => {
    const file = (state: string) => info.outputPath(size + '-' + state + '.png');
    const slug = size === 'desktop' ? 'volunteer' : 'coordinator';
    const name = size === 'desktop' ? 'Dev Volunteer' : 'Dev Coordinator';
    const pages: Page[] = [];
    async function open(who: string) {
      const page = await actor(browser, who, viewport);
      pages.push(page);
      return page;
    }
    try {
      const member = await open(slug);
      const lead = await open('barrio-1-lead');
      const outside = await open('teams-admin');
      const visitor = await open('anonymous');
      const admin = await open('admin');

      await test.step('Empty directory, no ticket and denied settings', async () => {
        await listings(outside, name, false);
        await expect(outside.getByText('You need a ticket for this event to declare your camping plans.')).toBeVisible();
        await focus(outside.getByText(empty, { exact: true }));
        await capture(outside, file('empty'));
        await visit(outside, '/Profile/Me', 'Profile/Me');
        await expect(outside.locator('#camping-plans')).toHaveCount(0);
        const denied = await postWithCsrf(outside, guide + '/Settings/' + eventId, 'freeCampingGuide=Forbidden');
        expect(denied.status()).toBe(302);
        const location = new URL(denied.headers().location, manifest.url);
        expect(location.pathname).toBe('/Account/AccessDenied');
        expect(location.searchParams.get('ReturnUrl')).toBe(guide + '/Settings/' + eventId);
        const noTicket = await postWithCsrf(outside, guide + '/Plan',
          'eventSettingsId=' + eventId + '&choice=Free&visibility=Everyone');
        expect(noTicket.headers().location).toBe('/Profile/Me');
        await visit(visitor, guide, 'FreeCamping/Index');
        await expect(visitor.getByText('The map will appear here when the free camping areas are published.')).toBeVisible();
        await expect(visitor.locator('main')).not.toContainText('Forbidden');
      });

      await test.step('Admin saves event resources, readable without signing in', async () => {
        await visit(admin, '/Settings#free-camping', 'Settings/Index');
        const past = admin.locator('form[action="/FreeCamping/Settings/' + previousEventId + '"]');
        await past.locator('..').locator('summary').click();
        await past.locator('[name=freeWaterUrl]').fill('https://past.example.invalid/water');
        await past.locator('[name=freeCampingGuide]').fill('Old event guidance');
        await past.locator('button').click();
        await expect(past.locator('[name=freeCampingGuide]')).toHaveValue('Old event guidance');
        await visit(visitor, guide, 'FreeCamping/Index');
        await expect(visitor.getByText('Old event guidance')).toHaveCount(0);
        await expect(visitor.locator('a[href*="past.example.invalid"]')).toHaveCount(0);
        await resources(admin, true);
        await focus(admin.locator('form[action="/FreeCamping/Settings/' + eventId + '"]'));
        await capture(admin, file('settings'));
        await visit(visitor, guide, 'FreeCamping/Index');
        await expect(visitor.getByText(tip)).toBeVisible();
        for (const href of [water, map]) {
          const link = visitor.locator('a[href="' + href + '"]');
          await expect(link).toBeVisible();
          await expect(link).toHaveAttribute('rel', 'noopener noreferrer');
          await expect(link).toHaveAttribute('target', '_blank');
        }
        await expect(visitor.getByRole('link', { name: 'Sign in to meet other free campers' })).toBeVisible();
        await expect(visitor.getByRole('heading', { name: directory })).toHaveCount(0);
        await capture(visitor, file('guide'), true);
      });

      await test.step('Private by default. A peer and a non-camper see different results', async () => {
        const profile = await editor(member);
        const stale = await postWithCsrf(member, guide + '/Plan',
          'eventSettingsId=' + previousEventId + '&choice=Free&visibility=Everyone');
        expect(stale.headers().location).toBe('/Profile/Me');
        await listings(outside, name, false);
        await expect(profile.locator('#camping-visibility-Private')).toBeChecked();
        await declare(lead, 'Free');
        await declare(member, 'Free');
        await listings(lead, name, false);
        await listings(admin, name, true);
        await listings(outside, name, false);
        await popover(outside, slug);
        await declare(member, 'Free', 'Group', file('declare'));
        await listings(lead, name, true);
        await popover(lead, slug, 'Free Camping');
        await listings(outside, name, false);
        await popover(outside, slug);
        await declare(member, 'Free', 'Everyone');
        await listings(outside, name, true);
        await focus(outside.locator('section li').filter({ hasText: name }));
        await capture(outside, file('directory'));
        await popover(outside, slug, 'Free Camping');
        await visit(visitor, guide, 'FreeCamping/Index');
        await expect(visitor.getByRole('heading', { name: directory })).toHaveCount(0);
        await expect(visitor.locator('body')).not.toContainText(name);
      });

      await test.step('Pending named request is private. Switching back withdraws it', async () => {
        const members = '/Camps/' + camp + '/Edit/Members';
        await declare(member, 'Named', 'Everyone');
        await expect(member.locator('#camping-plans')).toContainText('Waiting for your camp lead to confirm.');
        await listings(outside, name, false);
        await popover(outside, slug);
        await visit(lead, members, 'Camp/Members');
        const pending = lead.locator('li:has(form[action*="/Members/Approve/"])').filter({ hasText: name });
        await expect(pending).toBeVisible();
        await focus(pending);
        await capture(lead, file('pending'));
        await declare(member, 'Free', 'Everyone');
        await visit(lead, members, 'Camp/Members');
        await expect(pending).toHaveCount(0);
        await expect(lead.getByText('No pending requests.', { exact: true })).toBeVisible();
        await listings(outside, name, true);
        await declare(member, 'Decline');
        await expect(member.locator('#camping-plans')).toContainText('You chose not to answer.');
        await listings(outside, name, false);
        await declare(lead, 'Decline');
        await listings(admin, name, false);
        await popover(outside, slug);
        await focus(member.locator('#camping-plans'));
        await capture(member, file('withdrawn'));
        await resources(admin, false);
      });

      await test.step('Declining after confirmation hides the affiliation and preserves the roster and Early Entry', async () => {
        // Each viewport uses a different member on the same disposable season.
        await visit(admin, '/Camps/Admin', 'CampAdmin/Index');
        const allocation = await postWithCsrf(admin, '/Camps/Admin/SetCampSeasonEeSlotCount/' + seasonId, 'slotCount=2');
        expect(allocation.status()).toBe(302);
        expect(allocation.headers().location).toMatch(/^\/(Barrios|Camps)\/Admin$/);
        await declare(member, 'Named', 'Everyone');
        await visit(lead, '/Camps/' + camp + '/Edit/Members', 'Camp/Members');
        const request = lead.locator('li').filter({ hasText: name }).locator('form[action*="/Members/Approve/"] button');
        await request.click();
        const active = lead.locator('li:has(input[name=granted])').filter({ hasText: name });
        await expect(active).toBeVisible();
        // The form submits the next value. Once granted the only available action is revoke.
        const toggle = active.locator('form:has(input[name=granted])');
        await expect(toggle.locator('input[name=granted]')).toHaveValue('true');
        await toggle.getByRole('button').click();
        await expect(toggle.locator('input[name=granted]')).toHaveValue('false');
        await popover(outside, slug, 'Barrio 1');
        await declare(member, 'Decline');
        await popover(outside, slug);
        await visit(lead, '/Camps/' + camp + '/Edit/Members', 'Camp/Members');
        await expect(toggle.locator('input[name=granted]')).toHaveValue('false');
        await focus(active);
        await capture(lead, file('confirmed'));
      });
    } finally {
      for (const page of pages) await page.context().close();
    }
  });
}

test('Guide and ticket holder form use the selected language', async ({ browser }, info) => {
  const member = await actor(browser, 'volunteer', sizes.phone);
  const rows = [];
  try {
    for (const culture of manifest.cultures) {
      await language(member, culture);
      await visit(member, guide, 'FreeCamping/Index');
      await expect(member.locator('html')).toHaveAttribute('lang', culture);
      const intro = member.locator('section.card h2').first();
      await expect(intro).toBeVisible();
      const heading = await intro.innerText();
      await editor(member);
      await expect(member.locator('html')).toHaveAttribute('lang', culture);
      const save = await member.locator('#camping-plans button[type=submit]').innerText();
      expect(heading + save).not.toMatch(/Camps_Plans_/);
      rows.push({ culture, heading, save });
    }
    expect(new Set(rows.map(r => r.heading)).size).toBe(manifest.cultures.length);
    fs.writeFileSync(info.outputPath('cultures.json'), JSON.stringify(rows, null, 2));
    await language(member, 'en');
  } finally {
    await member.context().close();
  }
});
