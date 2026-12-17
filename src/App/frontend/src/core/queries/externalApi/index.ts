export type ExternalApisResult = { data: Record<string, unknown>; errors: Record<string, Error> };

/**
 * Narrow cache and fetch API for external-api queries.
 * This keeps TanStack Query details inside src/core/queries while still supporting lazy expression reads.
 */
export interface ExternalApiQueries {
  ensureLoaded: (instanceId: string | undefined, externalApiIds: string[]) => void;
  getCached: (instanceId: string | undefined, externalApiIds: string[]) => ExternalApisResult;
  /** Opaque identity that changes when cached data or fetch state changes. */
  getSnapshot: (instanceId: string | undefined, externalApiId: string) => object | undefined;
}
