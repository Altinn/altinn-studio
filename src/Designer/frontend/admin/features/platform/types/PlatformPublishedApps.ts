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
};

export type PlatformPublishedApps = {
  environment: string;
  countedAt: string | null;
  periodStart: string | null;
  appCount: number;
  serviceOwners: ServiceOwnerPublishedApps[];
  history: PublishedAppsDay[];
};
