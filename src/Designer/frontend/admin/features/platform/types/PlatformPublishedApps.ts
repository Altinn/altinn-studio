export type ServiceOwnerPublishedApps = {
  org: string;
  appCount: number;
  /** The day the count is from; before the latest count when the environment did not answer. */
  countedOn: string;
  appCountAtPeriodStart: number | null;
};

export type PublishedAppsDay = {
  date: string;
  appCount: number;
  addedCount: number;
  removedCount: number;
  /** The service owners whose environment did not answer, so an earlier count stands in for them that day. */
  notCounted: string[];
};

export type PlatformPublishedApps = {
  environment: string;
  countedAt: string | null;
  periodStart: string | null;
  /** False when counting started inside the period, so the numbers are from `periodStart` only. */
  coversPeriod: boolean;
  appCount: number;
  serviceOwners: ServiceOwnerPublishedApps[];
  history: PublishedAppsDay[];
};
