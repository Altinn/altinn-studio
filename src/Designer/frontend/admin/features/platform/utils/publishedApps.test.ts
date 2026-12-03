import { describe, expect, it } from 'vitest';
import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';
import { formatChange, publishedAppsSummary, serviceOwnerRows } from './publishedApps';

const publishedApps: PlatformPublishedApps = {
  environment: 'production',
  countedAt: '2026-12-03T04:00:00Z',
  periodStart: '2026-12-01',
  appCount: 150,
  serviceOwners: [
    { org: 'dat', appCount: 0, countedOn: '2026-12-03', appCountAtPeriodStart: 2 },
    { org: 'nav', appCount: 30, countedOn: '2026-12-02', appCountAtPeriodStart: 30 },
    { org: 'ssb', appCount: 120, countedOn: '2026-12-03', appCountAtPeriodStart: null },
  ],
  history: [
    { date: '2026-12-01', appCount: 140, addedCount: 0, removedCount: 0 },
    { date: '2026-12-02', appCount: 152, addedCount: 14, removedCount: 2 },
    { date: '2026-12-03', appCount: 150, addedCount: 1, removedCount: 3 },
  ],
};

describe('publishedApps', () => {
  describe('serviceOwnerRows', () => {
    it('measures the change from the start of the period', () => {
      const rows = serviceOwnerRows(publishedApps);
      expect(rows.map((row) => row.change)).toEqual([-2, 0, null]);
    });

    it('marks a count that is older than the latest count', () => {
      const rows = serviceOwnerRows(publishedApps);
      expect(rows.map((row) => row.staleSince)).toEqual([null, '2026-12-02', null]);
    });
  });

  describe('publishedAppsSummary', () => {
    it('counts service owners with apps and sums the changes of the period', () => {
      expect(publishedAppsSummary(publishedApps)).toEqual({
        serviceOwnersWithApps: 2,
        appCount: 150,
        change: 10,
        addedCount: 15,
        removedCount: 5,
      });
    });

    it('has no change when the period holds a single count', () => {
      const summary = publishedAppsSummary({
        ...publishedApps,
        history: publishedApps.history.slice(-1),
      });
      expect(summary.change).toBeNull();
    });
  });

  describe('formatChange', () => {
    it.each([
      [1200, '+1 200'],
      [-3, '−3'],
      [0, '0'],
    ])('formats %d as %s', (change, expected) => {
      expect(formatChange(change)).toBe(expected);
    });
  });
});
