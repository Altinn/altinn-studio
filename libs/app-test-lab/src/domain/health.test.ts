import { describe, expect, it } from 'vitest';

import type { CatalogApp } from './catalog.ts';
import { type AppStanding, failuresByCategory, healthOf, standingsByOrg } from './health.ts';
import type { FailureCategory, ResultStatus } from './results.ts';
import type { AppResult } from './run.ts';

const app = (id: string, runnable = true): CatalogApp => ({
  id,
  org: id.split('/')[0],
  app: id.split('/')[1],
  dir: `/apps/${id}`,
  runnable,
});

const results = (...statuses: ResultStatus[]) => statuses.map((status) => ({ status }));

describe('healthOf', () => {
  it('says an app that cannot run here is not runnable, whatever it did before', () => {
    expect(healthOf(app('ttd/a', false), results('passed'))).toBe('not-runnable');
  });

  it('says an app without a test result is untested', () => {
    expect(healthOf(app('ttd/a'), results('cancelled', 'skipped'))).toBe('untested');
  });

  it('takes the latest test result when the recent ones agree', () => {
    expect(healthOf(app('ttd/a'), results('failed', 'cancelled', 'failed'))).toBe('failed');
  });

  it('says an app that both passed and failed among its latest three tests is flaky', () => {
    expect(healthOf(app('ttd/a'), results('passed', 'failed', 'passed'))).toBe('flaky');
  });

  it('forgets a failure older than the latest three tests', () => {
    expect(healthOf(app('ttd/a'), results('passed', 'passed', 'passed', 'failed'))).toBe('passed');
  });
});

describe('standingsByOrg', () => {
  it('lists the service owners with the most failing apps first', () => {
    const standing = (id: string, health: AppStanding['health']) => ({ app: app(id), health });
    const byOrg = standingsByOrg([
      standing('abc/a', 'passed'),
      standing('xyz/a', 'failed'),
      standing('xyz/b', 'flaky'),
      standing('abc/b', 'passed'),
    ]);
    expect(byOrg.map(({ org, apps, counts }) => [org, apps, counts.failed, counts.passed])).toEqual(
      [
        ['xyz', 2, 1, 0],
        ['abc', 2, 0, 2],
      ],
    );
  });
});

describe('failuresByCategory', () => {
  it('counts the failing apps by the category of their latest result', () => {
    const failing = (id: string, category: FailureCategory) => ({
      app: app(id),
      health: 'failed' as const,
      latest: { category } as AppResult,
    });
    expect(
      failuresByCategory([
        failing('ttd/a', 'build'),
        failing('ttd/b', 'oracle-mismatch'),
        failing('ttd/c', 'oracle-mismatch'),
        { app: app('ttd/d'), health: 'flaky', latest: { category: 'start' } as AppResult },
      ]),
    ).toEqual([
      { category: 'oracle-mismatch', apps: 2 },
      { category: 'build', apps: 1 },
    ]);
  });
});
