import { defineConfig } from '@playwright/test';

// Runs against apps started with `studioctl run` on localtest. Not part of `yarn test`, which needs no running apps.
export default defineConfig({
  testDir: '.',
  timeout: 120_000,
  fullyParallel: true,
  reporter: 'list',
});
