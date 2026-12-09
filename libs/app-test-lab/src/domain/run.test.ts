import { describe, expect, it } from 'vitest';

import { defaultConcurrency, doneCount, statusCounts } from './run.ts';

const GIGABYTE = 1024 ** 3;

describe('defaultConcurrency', () => {
  it('runs one app per two cores when memory allows', () => {
    expect(defaultConcurrency(12, 64 * GIGABYTE)).toBe(6);
  });

  it('runs fewer apps when memory is short', () => {
    expect(defaultConcurrency(16, 8 * GIGABYTE)).toBe(5);
  });

  it('runs at least one app', () => {
    expect(defaultConcurrency(1, GIGABYTE)).toBe(1);
  });
});

describe('doneCount', () => {
  it('counts the apps that are done, whatever the outcome', () => {
    const counts = statusCounts([
      { status: 'passed', apps: 3 },
      { status: 'failed', apps: 2 },
      { status: 'skipped', apps: 1 },
      { status: 'testing', apps: 4 },
      { status: 'queued', apps: 5 },
    ]);
    expect(doneCount(counts)).toBe(6);
  });
});
