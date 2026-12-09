import { describe, expect, it } from 'vitest';

import type { CatalogApp } from './catalog.ts';
import { isSelection, selectApps } from './selection.ts';

const app = (id: string): CatalogApp => ({
  id,
  org: id.split('/')[0],
  app: id.split('/')[1],
  dir: `/apps/${id}`,
  runnable: true,
});

const catalog = [app('brg/konkurs'), app('dsb/brann'), app('dsb/el-tilsyn')];
const failing = new Set(['dsb/brann']);
const healthOf = (candidate: CatalogApp) => (failing.has(candidate.id) ? 'failed' : 'passed');
const idsOf = (apps: CatalogApp[]) => apps.map((selected) => selected.id);

describe('selectApps', () => {
  it.each([
    [{ kind: 'all' } as const, ['brg/konkurs', 'dsb/brann', 'dsb/el-tilsyn']],
    [{ kind: 'failed' } as const, ['dsb/brann']],
    [{ kind: 'org', org: 'dsb' } as const, ['dsb/brann', 'dsb/el-tilsyn']],
    [{ kind: 'search', query: ' TILSYN ' } as const, ['dsb/el-tilsyn']],
    [{ kind: 'app', id: 'brg/konkurs' } as const, ['brg/konkurs']],
    [
      { kind: 'apps', ids: ['dsb/el-tilsyn', 'brg/konkurs'] } as const,
      ['brg/konkurs', 'dsb/el-tilsyn'],
    ],
  ])('selects %o', (selection, expected) => {
    expect(idsOf(selectApps(catalog, healthOf, selection))).toEqual(expected);
  });
});

describe('isSelection', () => {
  it.each([
    [{ kind: 'all' }, true],
    [{ kind: 'org', org: 'dsb' }, true],
    [{ kind: 'org' }, false],
    [{ kind: 'search', query: '  ' }, false],
    [{ kind: 'apps', ids: ['dsb/brann'] }, true],
    [{ kind: 'apps', ids: [1] }, false],
    [{ kind: 'everything' }, false],
    ['all', false],
  ])('says whether %o is a selection', (value, expected) => {
    expect(isSelection(value)).toBe(expected);
  });
});
