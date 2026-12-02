export type EntityUpdated = {
  resourceName: string;
  /** The owner of the app, for an update of one app. */
  org?: string;
  /** The app, for an update of one app. A tab of another app ignores the update. */
  app?: string;
};
