import { test as setup } from '@playwright/test';
import { liveLoginAndSave } from '../helpers/auth';
import { manifest } from './demo';

setup('sign in for the existing access checks', async ({ browser }) => {
  for (const slug of ['volunteer', 'coordinator', 'shifts-admin', 'consent-admin', 'teams-admin'] as const) {
    const context = await browser.newContext({ baseURL: manifest.url, serviceWorkers: 'block' });
    try {
      await context.route('**/*', route =>
        new URL(route.request().url()).origin === manifest.url ? route.continue() : route.abort());
      await liveLoginAndSave(context, slug);
    } finally {
      await context.close();
    }
  }
});
