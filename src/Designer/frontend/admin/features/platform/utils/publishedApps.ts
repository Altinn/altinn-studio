import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';

export type ServiceOwnerRow = {
  org: string;
  appCount: number;
  /** Null when the service owner had no count at the start of the period. */
  change: number | null;
  /** The day of the count when it is older than the latest count, otherwise null. */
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
  const latestDay = publishedApps.history.at(-1)?.date;
  return publishedApps.serviceOwners.map((owner) => ({
    org: owner.org,
    appCount: owner.appCount,
    change:
      owner.appCountAtPeriodStart === null ? null : owner.appCount - owner.appCountAtPeriodStart,
    staleSince: owner.countedOn === latestDay ? null : owner.countedOn,
  }));
};

export const publishedAppsSummary = (
  publishedApps: PlatformPublishedApps,
): PublishedAppsSummary => {
  const { history, serviceOwners, appCount } = publishedApps;
  return {
    serviceOwnersWithApps: serviceOwners.filter((owner) => owner.appCount > 0).length,
    appCount,
    change: history.length > 1 ? appCount - history[0].appCount : null,
    addedCount: history.reduce((sum, day) => sum + day.addedCount, 0),
    removedCount: history.reduce((sum, day) => sum + day.removedCount, 0),
  };
};

export const formatChange = (change: number): string => {
  const formatted = new Intl.NumberFormat('nb').format(Math.abs(change));
  if (change > 0) return `+${formatted}`;
  if (change < 0) return `−${formatted}`;
  return '0';
};
