import type { AppTestOptions } from '@altinn-studio/app-test';
import { defineConfig } from '@playwright/test';

// Runs against the app started with `studioctl run --dev-frontend` on localtest.
export default defineConfig<AppTestOptions>({
  testDir: '.',
  timeout: 120_000,
  fullyParallel: true,
  reporter: 'list',
  use: { appDir: `${import.meta.dirname}/..` },
});
