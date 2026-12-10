import { isHttpError } from 'app-shared/utils/networking';
import type {
  CollectionWorkflowCounts,
  WorkflowCollectionListResponse,
} from 'admin/features/apps/types/workflows/WorkflowCollection';

/**
 * Traffic light for one instance's workflow-engine health.
 *
 * `NoData` is deliberately distinct from `Healthy`: the engine only holds instances with transition
 * activity, and retention hard-deletes settled workflows, so "the engine knows nothing about this
 * instance" must never render as "nothing is wrong".
 */
export enum WorkflowHealth {
  /** A primary workflow failed: the process is stuck and the user is blocked. */
  Failed = 'failed',
  /**
   * A primary workflow failed an attempt and waits to try again. The engine has not given up, but
   * the user is blocked meanwhile, and a failure that repeats needs a fix in the app.
   */
  Retrying = 'retrying',
  /**
   * An auxiliary workflow failed: the process went on, but work was lost and must be redriven.
   */
  AuxiliaryWorkflowFailed = 'auxiliaryWorkflowFailed',
  /** A primary workflow waits for an outcome that is not ready yet, such as a signature. */
  Waiting = 'waiting',
  /** A primary workflow waits for a message from outside, or for its deadline to pass. */
  Held = 'held',
  /** Work still in flight. Expected to resolve itself. */
  Active = 'active',
  /**
   * Nothing in flight and no outstanding failure. A written-off (`Abandoned`) failure counts as
   * settled here — the engine reports it in neither failed bucket — so the copy for this state
   * must claim only that nothing is outstanding, never that all work completed.
   */
  Healthy = 'healthy',
  /** The engine has no data for this instance: no transition activity, or pruned by retention. */
  NoData = 'noData',
  /**
   * The engine's answer never arrived, so nothing is known about this instance. Distinct from
   * `NoData`, which asserts that the engine holds nothing — a claim a failed request cannot make.
   */
  Unknown = 'unknown',
  /** The engine (or the gateway in front of it) is not reachable in this environment. */
  Unavailable = 'unavailable',
}

/**
 * Problem types that mean "the engine is not reachable here" rather than "something went wrong".
 * The engine is rolled out per environment, so an unreachable engine is a normal state, not an
 * error to shout about.
 */
export const ENGINE_UNAVAILABLE_PROBLEM_TYPES: readonly string[] = [
  'urn:altinn:studio:gateway:workflow-engine-unavailable',
  'urn:altinn:studio:designer:runtime-gateway-unavailable',
];

/**
 * Status codes that mean the same thing as the problem types above when no problem type survived.
 * Designer's pass-through forwards an empty upstream body as a bare status code, and an ingress or
 * service mesh in front of it can answer with an HTML body of its own, so the problem type is not
 * always there to read.
 */
const ENGINE_UNAVAILABLE_STATUS_CODES: readonly number[] = [502, 503, 504];

/**
 * Derives the traffic light from the engine's per-collection rollup, with the same precedence as
 * `deriveInstanceHealth` over loaded workflows: a blocked process, then a primary workflow
 * retrying, then a failed auxiliary workflow, then a primary workflow waiting on an outcome or a
 * message, then any work in flight. Absent counts mean no data — never green.
 */
export function deriveWorkflowHealth(
  counts: CollectionWorkflowCounts | undefined | null,
): WorkflowHealth {
  if (!counts) {
    return WorkflowHealth.NoData;
  }
  if (counts.primary.failed > 0) {
    return WorkflowHealth.Failed;
  }
  if (counts.primary.requeued > 0) {
    return WorkflowHealth.Retrying;
  }
  if (counts.auxiliary.failed > 0) {
    return WorkflowHealth.AuxiliaryWorkflowFailed;
  }
  if (counts.primary.waiting > 0) {
    return WorkflowHealth.Waiting;
  }
  if (counts.primary.held > 0) {
    return WorkflowHealth.Held;
  }
  if (activeWorkflowCount(counts) > 0) {
    return WorkflowHealth.Active;
  }
  return WorkflowHealth.Healthy;
}

/** One thing that is true of a collection with problems, and how many of its workflows it is true of. */
export type CollectionProblemState = {
  health: WorkflowHealth;
  count: number;
};

/**
 * What a collection with problems is in, worst first: a stuck process, lost auxiliary work, and
 * whatever is still in flight. Unlike `deriveWorkflowHealth`, which gives one verdict, this keeps
 * them apart, since a list of failures has to say both that a process is stuck and that work beside
 * it was lost. The work in flight is named with the same precedence as there, and counts the
 * workflows it names. The others in flight follow as active.
 */
export function collectionProblemStates(
  counts: CollectionWorkflowCounts,
): CollectionProblemState[] {
  const states: CollectionProblemState[] = [];
  if (counts.primary.failed > 0) {
    states.push({ health: WorkflowHealth.Failed, count: counts.primary.failed });
  }
  if (counts.auxiliary.failed > 0) {
    states.push({
      health: WorkflowHealth.AuxiliaryWorkflowFailed,
      count: counts.auxiliary.failed,
    });
  }
  const inFlight = deriveWorkflowHealth({
    ...counts,
    primary: { ...counts.primary, failed: 0 },
    auxiliary: { ...counts.auxiliary, failed: 0 },
  });
  if (inFlight === WorkflowHealth.Healthy) {
    return states;
  }
  const active = activeWorkflowCount(counts);
  const named = inFlightCount(inFlight, counts) ?? active;
  states.push({ health: inFlight, count: named });
  if (active > named) {
    states.push({ health: WorkflowHealth.Active, count: active - named });
  }
  return states;
}

/** How many workflows a verdict about a primary workflow in flight is true of. */
function inFlightCount(
  health: WorkflowHealth,
  { primary }: CollectionWorkflowCounts,
): number | undefined {
  switch (health) {
    case WorkflowHealth.Retrying:
      return primary.requeued;
    case WorkflowHealth.Waiting:
      return primary.waiting;
    case WorkflowHealth.Held:
      return primary.held;
    default:
      return undefined;
  }
}

/** Workflows of either role still in flight. */
export function activeWorkflowCount(counts: CollectionWorkflowCounts): number {
  return counts.primary.active + counts.auxiliary.active;
}

/**
 * Whether a failed request means "the engine is not reachable here".
 *
 * The problem type is the primary signal. A bad gateway, an unavailable upstream or a gateway
 * timeout says the same thing on its own, so those status codes count even when no problem type
 * came with them.
 */
export function isEngineUnavailableError(error: unknown): boolean {
  if (!isHttpError(error)) {
    return false;
  }
  const problemType = (error.response?.data as { type?: unknown } | undefined)?.type;
  if (typeof problemType === 'string' && ENGINE_UNAVAILABLE_PROBLEM_TYPES.includes(problemType)) {
    return true;
  }
  return ENGINE_UNAVAILABLE_STATUS_CODES.includes(error.response?.status ?? 0);
}

/**
 * Whether the workflow views explain the error in place — the engine is not reachable here, or
 * the user lacks the rights — so the shared error toast would only say it a second time.
 */
export function isShownInPlaceError(error: unknown): boolean {
  return (
    isEngineUnavailableError(error) ||
    (isHttpError(error) && error.response?.status === HTTP_FORBIDDEN)
  );
}

const HTTP_FORBIDDEN = 403;

/**
 * The engine's collection key is the bare instance GUID. The admin instance list already exposes it
 * that way (Storage's Studio endpoint strips the `{partyId}/` prefix), but this also accepts the
 * prefixed form so the join survives either shape. The GUID comes back in lower case, the way the
 * app runtime writes the key, since the engine matches keys exactly. Anything that is not a GUID
 * yields `undefined` and is never sent to the engine as a key.
 */
export function extractInstanceGuid(instanceId: string | undefined): string | undefined {
  if (!instanceId) {
    return undefined;
  }
  const lastSegment = instanceId.slice(instanceId.lastIndexOf('/') + 1);
  return GUID_PATTERN.test(lastSegment) ? lastSegment.toLowerCase() : undefined;
}

const GUID_PATTERN =
  /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;

/** One annotate request's worth of health: the keys asked for, and what came back. */
export type WorkflowHealthChunk = {
  keys: string[];
  /** True while this request is still in flight. Its keys are reported as pending, not as data. */
  isPending?: boolean;
  data?: WorkflowCollectionListResponse | null;
  error?: unknown;
};

export type WorkflowHealthLookup = {
  /**
   * Health per requested key, from the request that key was asked for in. A key the engine did not
   * answer for maps to `NoData`; a key whose request has not answered yet is absent.
   */
  healthByKey: Record<string, WorkflowHealth>;
  /** Keys whose own request is still in flight, so their verdict is not known yet. */
  pendingKeys: Set<string>;
};

/**
 * Folds the annotate responses for the loaded instance pages into one lookup.
 *
 * Every verdict is scoped to the request its key was asked for in, so one failed request never
 * erases what the others answered: only its own keys degrade. A key the engine returned no
 * collection for is unmatched — no data. A request that failed reports its keys as `Unavailable`
 * when the engine is not reachable here, and as `Unknown` otherwise: a failed request cannot claim
 * the engine holds nothing. Health enrichment must never turn into an error state for the instance
 * list it decorates, so no failure is propagated as one. Keys of a request still in flight are
 * reported as pending rather than pre-filled with a verdict, which would flash something false.
 */
export function mergeWorkflowHealth(chunks: WorkflowHealthChunk[]): WorkflowHealthLookup {
  const healthByKey: Record<string, WorkflowHealth> = {};
  const pendingKeys = new Set<string>();

  for (const chunk of chunks) {
    if (chunk.isPending) {
      for (const key of chunk.keys) {
        pendingKeys.add(key);
      }
      continue;
    }
    if (chunk.error) {
      const health = isEngineUnavailableError(chunk.error)
        ? WorkflowHealth.Unavailable
        : WorkflowHealth.Unknown;
      for (const key of chunk.keys) {
        healthByKey[key] = health;
      }
      continue;
    }
    const countsByKey = new Map(
      (chunk.data?.data ?? []).map((collection) => [collection.key, collection.workflowCounts]),
    );
    for (const key of chunk.keys) {
      healthByKey[key] = deriveWorkflowHealth(countsByKey.get(key));
    }
  }

  return { healthByKey, pendingKeys };
}
