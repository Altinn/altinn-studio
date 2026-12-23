import { describe, expect, it, vi } from 'vitest';
import type { TFunction } from 'i18next';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { PublishedAppsDay } from 'admin/features/platform/types/PlatformPublishedApps';
import { tooltipDetails } from './PublishedAppsChart';

vi.mock('react-chartjs-2');

const t = ((key: string, params?: Record<string, unknown>) =>
  textMock(key, params)) as unknown as TFunction;

const day: PublishedAppsDay = {
  date: '2026-12-02',
  appCount: 140,
  addedCount: 5,
  removedCount: 1,
  notCounted: [],
};

describe('tooltipDetails', () => {
  it('shows the new and the unpublished apps of the day', () => {
    expect(tooltipDetails(day, t)).toEqual([
      textMock('admin.platform.chart.tooltip_added', { count: 5, formatted: '5' }),
      textMock('admin.platform.chart.tooltip_removed', { count: 1, formatted: '1' }),
    ]);
  });

  it('names the service owners that did not answer', () => {
    expect(tooltipDetails({ ...day, notCounted: ['dat', 'nav'] }, t)).toContain(
      textMock('admin.platform.chart.tooltip_not_counted', { orgs: 'dat, nav' }),
    );
  });

  it('gives the number of service owners when there are too many to name', () => {
    const notCounted = ['a', 'b', 'c', 'd', 'e', 'f'];

    expect(tooltipDetails({ ...day, notCounted }, t)).toContain(
      textMock('admin.platform.chart.tooltip_not_counted_many', { formatted: '6' }),
    );
  });
});
