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
  /** How many different messages the group's failures have. More than one can mean more than one cause. */
  messageVariantCount: number;
  /** The largest variants, largest first. The engine returns a limited number of them. */
  messageVariants: WorkflowFailureMessageVariant[];
};

/**
 * The failures of one group that have the same message once the parts that differ per failure,
 * such as ids and timestamps, are replaced by an asterisk.
 */
export type WorkflowFailureMessageVariant = {
  /** Empty when the step recorded no message. */
  normalizedMessage: string;
  count: number;
  firstFailedAt: string;
  lastFailedAt: string;
  sampleWorkflowId: string;
  sampleCollectionKey?: string | null;
};

export type WorkflowFailureGroupListResponse = {
  /**
   * The engine's clock when it counted the groups. A resume takes what failed before it, which can
   * be more than was counted: a failure saved while the engine counted is not in the groups.
   */
  evaluatedAt: string;
  groups: WorkflowFailureGroup[];
};

export type ResumeFailedWorkflowsRequest = {
  stepOperationId: string;
  stepLabels: Record<string, string>;
  httpStatusCode: number | null;
  errorType: string | null;
  /** One message variant of the group, as the group list returned it. Absent: the whole group. */
  normalizedMessage?: string;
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
