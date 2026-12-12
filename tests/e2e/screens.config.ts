import { defineConfig } from '@playwright/test';
import { manifest } from './screens/demo';

// The standard auth helper also reads BASE_URL when seeding consent cookies.
process.env.BASE_URL = manifest.url;
export default defineConfig({
  projects: [
    { name: 'screens', testDir: './screens' },
    { name: 'accounts', testDir: './screens', testMatch: /accounts\.setup\.ts/ },
    {
      name: 'access', dependencies: ['accounts'], testDir: './tests',
      testMatch: /(?:onboarding|teams)\.spec\.ts/,
      grep: /Onboarding review access|can open (?:My Teams|the Create Team form|Teams Summary)/,
    },
  ],
  workers: 1, // The language switch writes the signed-in persona's preference.
  retries: 0,
  timeout: 180_000,
  expect: { timeout: 5_000 },
  reporter: [['list']],
  use: {
    browserName: 'chromium',
    baseURL: manifest.url,
    locale: 'en-US',
    serviceWorkers: 'block',
    screenshot: 'only-on-failure',
    launchOptions: { args: ['--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1'] },
  },
});
