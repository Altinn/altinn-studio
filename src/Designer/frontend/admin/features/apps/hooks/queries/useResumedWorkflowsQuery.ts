import { useQueries } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { workflowPath } from 'admin/features/apps/utils/apiPaths';
import type {
  ResumedWorkflowRead,
  ResumedWorkflowsOutcome,
} from 'admin/features/apps/utils/failureGroups';
import {
  TEST_BATCH_SIZE,
  isUnsettledResumedWorkflow,
  summarizeResumedWorkflows,
} from 'admin/features/apps/utils/failureGroups';
import { getWorkflowEngineResource } from 'admin/features/apps/utils/workflowEngineRequests';

const TEST_REFETCH_INTERVAL_MS = 2_000;

/** More workflows than a test are read less often, since each read is a request of its own. */
const REFETCH_INTERVAL_MS = 5_000;

export type ResumedWorkflows = {
  /** How the workflows have ended so far. */
  outcome: ResumedWorkflowsOutcome;
  /** The workflows in the order of the given ids, each as it was last read. */
  workflows: ResumedWorkflowRead[];
};

type WorkflowQueryState = {
  data?: WorkflowStatus | null;
  status: string;
  errorUpdatedAt: number;
};

// A query that has data keeps the status of its last read until the next one answers. One that
// has none goes back to pending each time the read is tried again, so there the time of the last
// error is what says that a read has failed.
const toRead = ({ data, status, errorUpdatedAt }: WorkflowQueryState): ResumedWorkflowRead => ({
  workflow: data,
  readFailed: status === 'error' || (data === undefined && errorUpdatedAt > 0),
});

/**
 * The workflows of a resume, as they are now. Each is read on its own and read again until it has
 * ended, so this is for a resume of a limited number of workflows and not for a large failure group.
 *
 * The reads belong to one run, which `runId` tells from the others. A workflow that an earlier run
 * resumed and that failed again is then read anew when the next run resumes it, and the earlier
 * failure is never shown as this run's.
 */
export const useResumedWorkflowsQuery = (
  org: string,
  env: string,
  app: string,
  workflowIds: string[],
  runId: number,
): ResumedWorkflows => {
  const interval =
    workflowIds.length > TEST_BATCH_SIZE ? REFETCH_INTERVAL_MS : TEST_REFETCH_INTERVAL_MS;
  return useQueries({
    queries: workflowIds.map((workflowId) => ({
      queryKey: [QueryKey.AppWorkflow, org, env, app, workflowId, 'resumed', runId],
      queryFn: ({ signal }: { signal: AbortSignal }) =>
        getWorkflowEngineResource<WorkflowStatus>(workflowPath(org, env, app, workflowId), signal),
      refetchInterval: (query: { state: WorkflowQueryState }) =>
        isUnsettledResumedWorkflow(toRead(query.state)) ? interval : false,
      meta: { hideDefaultError: true },
    })),
    combine: (results) => {
      const workflows = results.map(toRead);
      return { outcome: summarizeResumedWorkflows(workflows), workflows };
    },
  });
};
