import type {
  ResumeFailedWorkflowsRequest,
  ResumeFailedWorkflowsResponse,
  WorkflowFailureGroup,
  WorkflowFailureMessageVariant,
} from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { formatEngineErrorMessage, readEngineErrorMessage } from './engineErrorMessage';
import type { TFunction } from 'i18next';
import type { TaskNameOf } from 'admin/features/apps/hooks/useTaskNames';
import { stepDisplayName } from './stepNames';
import { PROCESS_ELEMENT_LABEL } from './workflowPhases';
import { ACTIVE_WORKFLOW_STATUSES } from './workflowRefetch';

/**
 * How many workflows the dialog proposes: a few, as a test before the operator decides on the rest.
 * Up to this many are released at once.
 */
export const TEST_BATCH_SIZE = 5;

/** The most workflows the engine resumes in one request. A larger group takes several. */
export const MAX_RESUME_REQUEST_SIZE = 1000;

/** The paces an operator can pick, in workflows per minute. */
export const PER_MINUTE_OPTIONS: readonly number[] = [30, 120, 600];

export const DEFAULT_PER_MINUTE = 120;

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
  return variantDetails(group) ?? group.messageVariants.map((variant) => variant.normalizedMessage);
}

/**
 * What the listed variants of a group all start with, for the group's row to say once. Empty when
 * the variants are listed with their whole messages, which start with the engine's own words.
 */
export function variantMessageLead(group: WorkflowFailureGroup): string {
  return sharedMessageLead(variantDetails(group) ?? []);
}

function variantDetails(group: WorkflowFailureGroup): string[] | undefined {
  const details = group.messageVariants.map(
    (variant) => readEngineErrorMessage(variant.normalizedMessage).detail,
  );
  const allDistinct = new Set(details).size === details.length;
  return details.every((detail) => detail !== undefined) && allDistinct
    ? (details as string[])
    : undefined;
}

const LEAD_END = ': ';

/**
 * What the given message texts all start with, up to and including their last shared colon, such
 * as "Service task 'archive' failed: ". A table that lists the texts under each other can then say
 * it once. Empty when there is one text only, when they share no such start, or when one of them
 * is nothing more than it.
 */
function sharedMessageLead(texts: string[]): string {
  if (texts.length < 2) {
    return '';
  }
  const [first, ...others] = texts;
  let shared = first.length;
  for (const text of others) {
    let index = 0;
    while (index < shared && index < text.length && text[index] === first[index]) {
      index += 1;
    }
    shared = index;
  }
  const leadEnd = first.slice(0, shared).lastIndexOf(LEAD_END);
  if (leadEnd < 0) {
    return '';
  }
  const lead = first.slice(0, leadEnd + LEAD_END.length);
  return texts.some((text) => text.length === lead.length) ? '' : lead;
}

/**
 * What the message of a group reads as when all its failures have the same one: the `detail` of
 * the app's problem, and otherwise the message as it came.
 */
export function failureGroupMessageText(group: WorkflowFailureGroup): string | undefined {
  const message = group.messageVariants[0]?.normalizedMessage || group.sampleMessage;
  return message ? failureMessageText(message) : undefined;
}

/** What one failure's message reads as: the `detail` of the app's problem, else the message as it came. */
export function failureMessageText(message: string): string {
  return readEngineErrorMessage(message).detail ?? formatEngineErrorMessage(message);
}

/** What the app libraries send as the error type of a failure that has none. */
const NO_ERROR_TYPE = 'Not specified';

/** The error type of a failure, when it has one. */
export function failureErrorType(errorType: string | null | undefined): string | undefined {
  return errorType && errorType !== NO_ERROR_TYPE ? errorType : undefined;
}

/** The step a failure group, or a single failure, failed on. */
export type FailedStepRef = Pick<WorkflowFailureGroup, 'stepOperationId' | 'stepLabels'>;

/** A failure knows the step that failed, not the workflow it failed in. */
const NO_WORKFLOW = { operationId: '' };

/**
 * What the failed step is called in the panel. It is the name the step has in an instance's
 * workflows, so that an operator who opens the example instance finds the step again.
 */
export function failureGroupStepName(
  group: FailedStepRef,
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
export function failureGroupTask(group: FailedStepRef): string | undefined {
  return group.stepLabels?.[PROCESS_ELEMENT_LABEL] || undefined;
}

/**
 * Resumes a failure group, or one message variant of it, through `send`, which posts one request
 * to the engine.
 *
 * It takes `limit` workflows, oldest failure first, and everything of the target when no limit is
 * given. The engine takes a limited number of workflows per request, so the request is repeated
 * until that many are taken or nothing is left. Each request continues the pace of the one before
 * it, and without `perMinute` the workflows are released at once. The loop also ends when a request
 * resumes nothing: what is left is then held by someone else, and asking again would not end.
 *
 * Every request carries the same `failedBefore`, so a workflow that this run resumes and that
 * fails again is never resumed twice.
 */
export async function resumeFailureGroup(
  send: (request: ResumeFailedWorkflowsRequest) => Promise<ResumeFailedWorkflowsResponse | null>,
  { group, variant }: ResumeTarget,
  failedBefore: string,
  limit?: number,
  perMinute?: number,
): Promise<ResumeGroupResult> {
  const paced = perMinute !== undefined;
  const result: ResumeGroupResult = { resumed: [], remaining: 0 };

  for (;;) {
    const wanted = limit === undefined ? MAX_RESUME_REQUEST_SIZE : limit - result.resumed.length;
    const response = await send({
      stepOperationId: group.stepOperationId,
      stepLabels: group.stepLabels ?? {},
      httpStatusCode: group.httpStatusCode ?? null,
      errorType: group.errorType ?? null,
      ...(variant ? { normalizedMessage: variant.normalizedMessage } : {}),
      failedBefore,
      limit: Math.min(wanted, MAX_RESUME_REQUEST_SIZE),
      ...(paced ? { perMinute } : {}),
      ...(paced && result.lastReleaseAt ? { releaseAfter: result.lastReleaseAt } : {}),
    });

    const resumed = response?.resumed ?? [];
    result.resumed.push(...resumed);
    result.remaining = response?.remaining ?? 0;
    result.lastReleaseAt = response?.lastReleaseAt ?? result.lastReleaseAt;

    const tookTheLimit = limit !== undefined && result.resumed.length >= limit;
    if (tookTheLimit || result.remaining === 0 || resumed.length === 0) {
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

/**
 * Where a resumed workflow stands. One that has not been read counts as active, and one that ended
 * without completing has failed again.
 */
export function resumedWorkflowState(
  workflow: WorkflowStatus | null | undefined,
): keyof ResumedWorkflowsOutcome {
  if (!workflow || ACTIVE_WORKFLOW_STATUSES.includes(workflow.overallStatus)) {
    return 'active';
  }
  return workflow.overallStatus === 'Completed' ? 'completed' : 'failed';
}

/** How the workflows of a resume have ended so far. */
export function summarizeResumedWorkflows(
  workflows: (WorkflowStatus | null | undefined)[],
): ResumedWorkflowsOutcome {
  const outcome: ResumedWorkflowsOutcome = { completed: 0, failed: 0, active: 0 };
  for (const workflow of workflows) {
    outcome[resumedWorkflowState(workflow)] += 1;
  }
  return outcome;
}

/**
 * The most resumed workflows the panel follows one by one. Each is a request of its own every few
 * seconds until it has ended, so a larger resume only says how many it put back in the queue.
 */
export const MAX_FOLLOWED_WORKFLOWS = 100;
