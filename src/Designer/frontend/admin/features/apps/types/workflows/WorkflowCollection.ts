import type { WorkflowRole } from './WorkflowStatus';

/**
 * Wire types for the workflow-engine collection reads exposed by Designer's admin API
 * (`designer/api/v1/admin/workflows/{org}/{env}/{app}/collections`). Designer passes the engine
 * DTOs through unmodified, so these mirror the engine's camelCase JSON. Only the fields this UI
 * consumes are typed.
 *
 * A collection key is the bare instance GUID: the app runtime enqueues every process transition
 * under `collectionKey = instanceGuid` in the namespace `{org}/{app}`.
 */

/**
 * Status counts for the workflows of one role. There is deliberately no "settled" bucket — settled
 * workflows are what the counts leave out.
 */
export type WorkflowRoleCounts = {
  /** Workflows in a non-terminal status (Enqueued, Processing, Requeued, Waiting, Held). */
  active: number;
  /** Workflows in an unsuccessfully terminal status (Failed, Canceled, DependencyFailed). */
  failed: number;
  /** The ones among `active` waiting to try again after a failed attempt. */
  requeued: number;
  /** The ones among `active` parked until an outcome they wait for is ready. */
  waiting: number;
  /** The ones among `active` parked on a mailbox. */
  held: number;
};

/**
 * Per-collection status rollup, split by workflow role. A failed primary workflow means the process
 * is stuck; a failed auxiliary workflow means work was lost and must be redriven, while the process
 * went on.
 */
export type CollectionWorkflowCounts = {
  /** Every workflow in the collection, regardless of status or role. */
  total: number;
  primary: WorkflowRoleCounts;
  auxiliary: WorkflowRoleCounts;
};

/**
 * The newest failed workflow of a collection, with the last error of the step it failed on. A
 * collection can hold more failed workflows than this one.
 */
export type CollectionLatestFailure = {
  workflowId: string;
  failedAt: string;
  stepOperationId: string;
  /** Empty for a step without labels. */
  stepLabels: Record<string, string>;
  httpStatusCode?: number;
  errorType?: string;
  /** Cut off by the engine when it is very long. */
  message?: string;
};

export type WorkflowCollection = {
  /** The bare instance GUID. */
  key: string;
  /** `{org}/{app}`. */
  namespace: string;
  createdAt: string;
  updatedAt?: string;
  /**
   * Absent only on an engine older than the rollup (additive wire contract). Treated as "no data"
   * rather than "healthy" — see `deriveWorkflowHealth`.
   */
  workflowCounts?: CollectionWorkflowCounts;
  /** Absent when no workflow of the collection is failed, and on an engine that does not report it. */
  latestFailure?: CollectionLatestFailure;
};

export type WorkflowCollectionListResponse = {
  data: WorkflowCollection[];
  pageSize: number;
  totalCount: number;
  /** Opaque cursor for the next page. Null/absent on the last page. Never parse or construct it. */
  nextCursor?: string | null;
  /**
   * Requested keys with no collection row, populated only in annotate mode (`?key=`). An unmatched
   * key means the engine has no data for that instance — a pre-v9 app, an instance with no
   * transition activity, or data already pruned by retention. It never means "no failures".
   */
  unmatchedKeys?: string[];
};

/** Values accepted by the collections discovery filter (`?failures=`). */
export type CollectionFailureFilter = 'Any' | WorkflowRole;
