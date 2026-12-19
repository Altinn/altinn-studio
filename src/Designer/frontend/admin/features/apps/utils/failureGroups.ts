import type {
  ResumeFailedWorkflowsRequest,
  ResumeFailedWorkflowsResponse,
  WorkflowFailureGroup,
  WorkflowFailureMessageVariant,
} from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { formatEngineErrorMessage, readEngineErrorMessage } from './engineErrorMessage';
import type { TFunction } from 'i18next';
import { isHttpError } from 'app-shared/utils/networking';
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

/** How far ahead the engine schedules a release. It refuses a request that continues a pace past it. */
const MAX_RELEASE_DELAY_MINUTES = 24 * 60;

/**
 * Whether the engine can release this many workflows at this pace. A run that takes longer than
 * the engine schedules ahead is refused partway, when a request has to continue the pace past it.
 */
export function fitsReleaseWindow(count: number, perMinute: number): boolean {
  return count / perMinute <= MAX_RELEASE_DELAY_MINUTES;
}

export type ResumeGroupResult = {
  /** The workflows that were resumed, in the order the engine releases them. */
  resumed: string[];
  /**
   * Workflows that had stopped because they depend on a resumed one, and that the engine put back
   * in the queue with it. They come on top of the number the operator asked for.
   */
  dependents: string[];
  /** Failed workflows of the group that were not resumed, as of the last request that was answered. */
  remaining: number;
  /** When the last resumed workflow becomes runnable. */
  lastReleaseAt?: string;
  /** The request the run ended on, when it failed. What the requests before it resumed stays resumed. */
  stopped?: ResumeStop;
};

export type ResumeStop = {
  /** How many workflows the failed request asked for. */
  asked: number;
  /**
   * The engine refused the request, so it resumed none of them. Otherwise the answer never arrived,
   * and the engine may have resumed them.
   */
  refused: boolean;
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
 *
 * A request that fails ends the run without throwing, since the requests before it have resumed
 * workflows that the operator has to be told about. The result then says which request it was.
 */
export async function resumeFailureGroup(
  send: (request: ResumeFailedWorkflowsRequest) => Promise<ResumeFailedWorkflowsResponse | null>,
  target: ResumeTarget,
  failedBefore: string,
  limit?: number,
  perMinute?: number,
): Promise<ResumeGroupResult> {
  const { group, variant } = target;
  const paced = perMinute !== undefined;
  const result: ResumeGroupResult = { resumed: [], dependents: [], remaining: 0 };
  let left = resumeTargetCount(target);

  for (;;) {
    const wanted = limit === undefined ? MAX_RESUME_REQUEST_SIZE : limit - result.resumed.length;
    const requestLimit = Math.min(wanted, MAX_RESUME_REQUEST_SIZE);
    let response: ResumeFailedWorkflowsResponse | null;
    try {
      response = await send({
        stepOperationId: group.stepOperationId,
        stepLabels: group.stepLabels ?? {},
        httpStatusCode: group.httpStatusCode ?? null,
        errorType: group.errorType ?? null,
        ...(variant ? { normalizedMessage: variant.normalizedMessage } : {}),
        failedBefore,
        limit: requestLimit,
        ...(paced ? { perMinute } : {}),
        ...(paced && result.lastReleaseAt ? { releaseAfter: result.lastReleaseAt } : {}),
      });
    } catch (error) {
      result.stopped = {
        asked: Math.max(1, Math.min(requestLimit, left)),
        refused: isRefusal(error),
      };
      return result;
    }

    const resumed = response?.resumed ?? [];
    result.resumed.push(...resumed);
    result.dependents.push(...(response?.cascadeResumed ?? []));
    result.remaining = response?.remaining ?? 0;
    result.lastReleaseAt = response?.lastReleaseAt ?? result.lastReleaseAt;
    left = result.remaining;

    const tookTheLimit = limit !== undefined && result.resumed.length >= limit;
    if (tookTheLimit || result.remaining === 0 || resumed.length === 0) {
      return result;
    }
  }
}

const HTTP_CLIENT_ERROR = 400;
const HTTP_SERVER_ERROR = 500;

/**
 * Whether a failed request was refused, so that nothing came of it. Any other failure, such as a
 * bad gateway or a lost connection, can come after the engine did what was asked.
 */
function isRefusal(error: unknown): boolean {
  const status = isHttpError(error) ? error.response?.status : undefined;
  return status !== undefined && status >= HTTP_CLIENT_ERROR && status < HTTP_SERVER_ERROR;
}

/** What is known of one resumed workflow. */
export type ResumedWorkflowRead = {
  /** What the last read that answered said. Undefined until one has. */
  workflow: WorkflowStatus | null | undefined;
  /** The latest read failed, so `workflow` is at most what was last known. */
  readFailed: boolean;
};

export type ResumedWorkflowsOutcome = {
  completed: number;
  /** Ended without completing, which for a resumed workflow means it failed again. */
  failed: number;
  /** Read as still queued or running. */
  active: number;
  /** Not read yet. */
  unread: number;
  /** Could not be read, so nothing is known about where it stands. */
  unknown: number;
};

/**
 * Where a resumed workflow stands. Only the latest read says that it is active: one that has not
 * been read is neither active nor ended, and neither is one whose latest read failed, whatever an
 * earlier read said. One that ended without completing has failed again.
 */
export function resumedWorkflowState({
  workflow,
  readFailed,
}: ResumedWorkflowRead): keyof ResumedWorkflowsOutcome {
  if (readFailed || workflow === null) {
    return 'unknown';
  }
  if (!workflow) {
    return 'unread';
  }
  if (ACTIVE_WORKFLOW_STATUSES.includes(workflow.overallStatus)) {
    return 'active';
  }
  return workflow.overallStatus === 'Completed' ? 'completed' : 'failed';
}

/** Whether the workflow has to be read again to know how it ended. */
export function isUnsettledResumedWorkflow(read: ResumedWorkflowRead): boolean {
  const state = resumedWorkflowState(read);
  return state !== 'completed' && state !== 'failed';
}

/** How the workflows of a resume have ended so far. */
export function summarizeResumedWorkflows(reads: ResumedWorkflowRead[]): ResumedWorkflowsOutcome {
  const outcome: ResumedWorkflowsOutcome = {
    completed: 0,
    failed: 0,
    active: 0,
    unread: 0,
    unknown: 0,
  };
  for (const read of reads) {
    outcome[resumedWorkflowState(read)] += 1;
  }
  return outcome;
}

/**
 * The most workflows of a resume the panel follows one by one, dependents included. Each is a
 * request of its own every few seconds until it has ended, so a larger resume only says how many
 * it put back in the queue.
 */
export const MAX_FOLLOWED_WORKFLOWS = 100;
