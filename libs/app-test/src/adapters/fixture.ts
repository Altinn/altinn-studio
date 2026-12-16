import { test as base, expect } from '@playwright/test';

import type { Scenario } from '../domain/scenario.ts';
import { appMap } from './app-directory.ts';
import { AppSession } from './app-session.ts';
import { DEFAULT_LOCALTEST_URL } from './localtest.ts';
import { failureLines, runScenario } from './scenario-runner.ts';

export interface AppTestOptions {
  /** The app's repository folder, which holds App/. Defaults to APP_TEST_APP_DIR, then the working directory. */
  appDir: string;
  localtestUrl: string;
  /** How long a check waits for a component to render as expected once the app has settled, in ms. 1 second by default. */
  renderTimeout: number | undefined;
}

export const test = base.extend<{ app: AppSession }, AppTestOptions>({
  appDir: [process.env.APP_TEST_APP_DIR ?? process.cwd(), { option: true, scope: 'worker' }],
  localtestUrl: [
    process.env.APP_TEST_LOCALTEST_URL ?? DEFAULT_LOCALTEST_URL,
    { option: true, scope: 'worker' },
  ],
  renderTimeout: [undefined, { option: true, scope: 'worker' }],
  app: async ({ page, appDir, localtestUrl, renderTimeout }, use) => {
    await use(new AppSession(page, appMap(appDir), { localtestUrl, renderTimeout }));
  },
});

/** A test written as data. It fails with every check that did not hold, one line each. */
export function scenario(name: string, definition: Omit<Scenario, 'name'>): void {
  test(name, async ({ app }) => {
    const result = await runScenario(app, { name, ...definition });
    expect(failureLines(result)).toEqual([]);
  });
}

export { expect };
