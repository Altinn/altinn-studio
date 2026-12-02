import type {
  ResumeFailedWorkflowsRequest,
  ResumeFailedWorkflowsResponse,
  WorkflowFailureGroup,
  WorkflowFailureMessageVariant,
} from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { readEngineErrorMessage } from './engineErrorMessage';
import type { TFunction } from 'i18next';
import type { TaskNameOf } from 'admin/features/apps/hooks/useTaskNames';
import { stepDisplayName } from './stepNames';
import { PROCESS_ELEMENT_LABEL } from './workflowPhases';
import { ACTIVE_WORKFLOW_STATUSES } from './workflowRefetch';

/** How many workflows a test resumes before the operator decides on the rest. */
export const TEST_BATCH_SIZE = 5;

/** The most workflows the engine resumes in one request. A larger group takes several. */
export const MAX_RESUME_REQUEST_SIZE = 1000;

/** The paces an operator can pick, in workflows per minute. */
export const PER_MINUTE_OPTIONS: readonly number[] = [30, 120, 600];

export const DEFAULT_PER_MINUTE = 120;

/** A test of a few workflows, or every workflow in the group. */
export type ResumeScope = 'test' | 'all';

export type ResumeGroupResult = {
  /** The workflows that were resumed, in the order the engine releases them. */
  resumed: string[];
  /** Failed workflows of the group that were not resumed. */
  remaining: number;
  /** When the last resumed workflow becomes runnable. */
  lastReleaseAt?: string;
};

/** What one resume takes: a whole failure group, or one message variant of it. */
export type ResumeTarget = {
  group: WorkflowFailureGroup;
  variant?: WorkflowFailureMessageVariant;
};

/** Identifies a group, or one of its message variants, among the groups of one app. */
export function failureGroupKey({ group, variant }: ResumeTarget): string {
  return JSON.stringify([
    group.stepOperationId,
    Object.entries(group.stepLabels ?? {}).toSorted(([first], [second]) =>
      first.localeCompare(second),
    ),
    group.httpStatusCode ?? null,
    group.errorType ?? null,
    variant ? variant.normalizedMessage : null,
  ]);
}

/** How many failed workflows the target holds. */
export function resumeTargetCount({ group, variant }: ResumeTarget): number {
  return variant ? variant.count : group.count;
}

/** Whether the group's failures have more than one message, so that it may hold more than one cause. */
export function hasSeveralMessages(group: WorkflowFailureGroup): boolean {
  return group.messageVariantCount > 1;
}

/**
 * What each message variant of a group is listed as, in the order of `group.messageVariants`.
 *
 * The engine records the app's whole answer as the message, and the group's row already shows the
 * error type and the HTTP status from it. What tells the variants apart is the problem's `detail`,
 * so that is what is listed. When a message has no detail, or two variants would then read the
 * same, every variant of the group is listed with its whole message instead.
 */
export function variantMessageTexts(group: WorkflowFailureGroup): string[] {
  const whole = group.messageVariants.map((variant) => variant.normalizedMessage);
  const details = whole.map((message) => readEngineErrorMessage(message).detail);
  const allDistinct = new Set(details).size === details.length;
  return details.every((detail) => detail !== undefined) && allDistinct
    ? (details as string[])
    : whole;
}

/** A failure group knows the step that failed, not the workflows it failed in. */
const NO_WORKFLOW = { operationId: '' };

/**
 * What the failed step is called in the panel. It is the name the step has in an instance's
 * workflows, so that an operator who opens the example instance finds the step again.
 */
export function failureGroupStepName(
  group: WorkflowFailureGroup,
  t: TFunction,
  taskNameOf?: TaskNameOf,
): string {
  return stepDisplayName(
    { operationId: group.stepOperationId, labels: group.stepLabels ?? undefined },
    NO_WORKFLOW,
    t,
    taskNameOf,
  );
}

/** The id of the process task the failed step ran for, when the app libraries say which. */
export function failureGroupTask(group: WorkflowFailureGroup): string | undefined {
  return group.stepLabels?.[PROCESS_ELEMENT_LABEL] || undefined;
}

/**
 * Resumes a failure group, or one message variant of it, through `send`, which posts one request
 * to the engine.
 *
 * A test is one request for a few workflows, released at once. Everything else repeats the request
 * until nothing of the group is left, since the engine takes a limited number of workflows per
 * request. Each request continues the pace of the one before it. The loop also ends when a request
 * resumes nothing: what is left is then held by someone else, and asking again would not end.
 *
 * Every request carries the same `failedBefore`, so a workflow that this run resumes and that
 * fails again is never resumed twice.
 */
export async function resumeFailureGroup(
  send: (request: ResumeFailedWorkflowsRequest) => Promise<ResumeFailedWorkflowsResponse | null>,
  { group, variant }: ResumeTarget,
  failedBefore: string,
  scope: ResumeScope,
  perMinute?: number,
): Promise<ResumeGroupResult> {
  const paced = scope === 'all' && perMinute !== undefined;
  const result: ResumeGroupResult = { resumed: [], remaining: 0 };

  for (;;) {
    const response = await send({
      stepOperationId: group.stepOperationId,
      stepLabels: group.stepLabels ?? {},
      httpStatusCode: group.httpStatusCode ?? null,
      errorType: group.errorType ?? null,
      ...(variant ? { normalizedMessage: variant.normalizedMessage } : {}),
      failedBefore,
      limit: scope === 'test' ? TEST_BATCH_SIZE : MAX_RESUME_REQUEST_SIZE,
      ...(paced ? { perMinute } : {}),
      ...(paced && result.lastReleaseAt ? { releaseAfter: result.lastReleaseAt } : {}),
    });

    const resumed = response?.resumed ?? [];
    result.resumed.push(...resumed);
    result.remaining = response?.remaining ?? 0;
    result.lastReleaseAt = response?.lastReleaseAt ?? result.lastReleaseAt;

    if (scope === 'test' || result.remaining === 0 || resumed.length === 0) {
      return result;
    }
  }
}

export type ResumedWorkflowsOutcome = {
  completed: number;
  /** Ended without completing, which for a resumed workflow means it failed again. */
  failed: number;
  /** Still queued or running, or not read yet. */
  active: number;
};

/** How the workflows of a test have ended so far. An entry that has not been read counts as active. */
export function summarizeResumedWorkflows(
  workflows: (WorkflowStatus | null | undefined)[],
): ResumedWorkflowsOutcome {
  const outcome: ResumedWorkflowsOutcome = { completed: 0, failed: 0, active: 0 };
  for (const workflow of workflows) {
    if (!workflow || ACTIVE_WORKFLOW_STATUSES.includes(workflow.overallStatus)) {
      outcome.active += 1;
    } else if (workflow.overallStatus === 'Completed') {
      outcome.completed += 1;
    } else {
      outcome.failed += 1;
    }
  }
  return outcome;
}
