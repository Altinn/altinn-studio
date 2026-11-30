/**
 * Wire types for the workflow engine's failure groups and bulk resume, as Designer's admin API
 * passes them through (`…/workflows/failures` and `…/workflows/resume`).
 */

/**
 * The failed workflows of an app that failed the same way: on the same step, with the same labels
 * on it, and with the same HTTP status and error type in the step's last error.
 */
export type WorkflowFailureGroup = {
  stepOperationId: string;
  /** Empty for a step without labels. */
  stepLabels: Record<string, string>;
  /** Null when the last error recorded none. */
  httpStatusCode?: number | null;
  errorType?: string | null;
  count: number;
  firstFailedAt: string;
  lastFailedAt: string;
  /** The last error's message from the newest failure in the group. */
  sampleMessage?: string | null;
  sampleWorkflowId: string;
  /** The bare instance GUID for workflows enqueued by the app runtime. */
  sampleCollectionKey?: string | null;
};

export type WorkflowFailureGroupListResponse = {
  /** The engine's clock when it counted the groups. The cutoff for resuming exactly what was counted. */
  evaluatedAt: string;
  groups: WorkflowFailureGroup[];
};

export type ResumeFailedWorkflowsRequest = {
  stepOperationId: string;
  stepLabels: Record<string, string>;
  httpStatusCode: number | null;
  errorType: string | null;
  /** Only workflows that failed before this instant. The engine requires it. */
  failedBefore: string;
  limit: number;
  /** How many of the resumed workflows the engine releases each minute. Absent: all at once. */
  perMinute?: number;
  /** The `lastReleaseAt` of the request before this one, to keep one pace across requests. */
  releaseAfter?: string;
};

export type ResumeFailedWorkflowsResponse = {
  resumedAt: string;
  resumed: string[];
  cascadeResumed: string[];
  lastReleaseAt?: string | null;
  /** Failed workflows that still match the request. */
  remaining: number;
};
