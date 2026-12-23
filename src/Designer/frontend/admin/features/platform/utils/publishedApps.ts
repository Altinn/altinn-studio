import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';

export const MONTHS_PER_YEAR = 12;

/** The length of the day in an ISO timestamp: yyyy-MM-dd. */
const DAY_LENGTH = 10;

type ServiceOwnerRow = {
  org: string;
  appCount: number;
  /** Null when the service owner had no count at the start of the period. */
  change: number | null;
  /** The day the service owner was counted when that is before the latest count, otherwise null. */
  staleSince: string | null;
};

export type PublishedAppsSummary = {
  serviceOwnersWithApps: number;
  appCount: number;
  /** Null when the period holds a single count, so there is nothing to compare with. */
  change: number | null;
  addedCount: number;
  removedCount: number;
};

export const serviceOwnerRows = (publishedApps: PlatformPublishedApps): ServiceOwnerRow[] => {
  // The days of the history are the day before each count, so they cannot tell which count is the latest.
  const latestCountDay =
    publishedApps.countedAt === null
      ? null
      : new Date(publishedApps.countedAt).toISOString().slice(0, DAY_LENGTH);
  return publishedApps.serviceOwners.map((owner) => ({
    org: owner.org,
    appCount: owner.appCount,
    change:
      owner.appCountAtPeriodStart === null ? null : owner.appCount - owner.appCountAtPeriodStart,
    staleSince: owner.countedOn === latestCountDay ? null : owner.countedOn,
  }));
};

export const publishedAppsSummary = (
  publishedApps: PlatformPublishedApps,
): PublishedAppsSummary => {
  const { history, serviceOwners, appCount } = publishedApps;
  // The change is measured from the end of the first day, so what happened during that day is not part of it.
  const daysAfterTheFirst = history.slice(1);
  return {
    serviceOwnersWithApps: serviceOwners.filter((owner) => owner.appCount > 0).length,
    appCount,
    change: history.length > 1 ? appCount - history[0].appCount : null,
    addedCount: daysAfterTheFirst.reduce((sum, day) => sum + day.addedCount, 0),
    removedCount: daysAfterTheFirst.reduce((sum, day) => sum + day.removedCount, 0),
  };
};

export const formatChange = (change: number): string => {
  const formatted = formatNumber(Math.abs(change));
  if (change > 0) return `+${formatted}`;
  if (change < 0) return `−${formatted}`;
  return '0';
};

export const formatNumber = (value: number): string => new Intl.NumberFormat('nb').format(value);

/** Formats a day (yyyy-MM-dd) or a point in time as a date, such as 3. desember 2026. */
export const formatDay = (day: string | number): string =>
  new Date(day).toLocaleDateString('nb-NO', { day: 'numeric', month: 'long', year: 'numeric' });
