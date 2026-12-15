import { readdirSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { appMapToMarkdown } from '../domain/app-map/markdown.ts';
import { appMap } from './app-directory.ts';

// Approval tests: the map of every test app is kept as a golden file, so that a change to how app-test reads apps
// shows up as a diff to review. Run `yarn test -u` to accept the new output. The files end in .snap, which the spell
// check and Prettier leave alone, since the app texts in them are data.
const testApps = join(import.meta.dirname, '../../../../src/test/apps');
const apps = readdirSync(testApps, { withFileTypes: true })
  .filter((entry) => entry.isDirectory() && readdirSync(join(testApps, entry.name)).includes('App'))
  .map((entry) => entry.name)
  .sort();

describe('the map of each test app', () => {
  it('finds the test apps', () => {
    expect(apps.length).toBeGreaterThan(0);
  });

  it.each(apps)('%s', async (app) => {
    await expect(appMapToMarkdown(appMap(join(testApps, app)))).toMatchFileSnapshot(
      `./__golden__/app-map/${app}.md.snap`,
    );
  });
});
