import { test as base } from '@playwright/test';

import { appMap } from './app-directory.ts';
import { AppSession } from './app-session.ts';
import { DEFAULT_LOCALTEST_URL } from './localtest.ts';

export interface AppTestOptions {
  /** The app's repository folder, which holds App/. Defaults to APP_TEST_APP_DIR, then the working directory. */
  appDir: string;
  localtestUrl: string;
}

export const test = base.extend<{ app: AppSession }, AppTestOptions>({
  appDir: [process.env.APP_TEST_APP_DIR ?? process.cwd(), { option: true, scope: 'worker' }],
  localtestUrl: [
    process.env.APP_TEST_LOCALTEST_URL ?? DEFAULT_LOCALTEST_URL,
    { option: true, scope: 'worker' },
  ],
  app: async ({ page, appDir, localtestUrl }, use) => {
    await use(new AppSession(page, appMap(appDir), { localtestUrl }));
  },
});

export { expect } from '@playwright/test';
