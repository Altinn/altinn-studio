import { useQueries } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { workflowPath } from 'admin/features/apps/utils/apiPaths';
import type { ResumedWorkflowsOutcome } from 'admin/features/apps/utils/failureGroups';
import {
  TEST_BATCH_SIZE,
  resumedWorkflowState,
  summarizeResumedWorkflows,
} from 'admin/features/apps/utils/failureGroups';
import { getWorkflowEngineResource } from 'admin/features/apps/utils/workflowEngineRequests';

const TEST_REFETCH_INTERVAL_MS = 2_000;

/** More workflows than a test are read less often, since each read is a request of its own. */
const REFETCH_INTERVAL_MS = 5_000;

export type ResumedWorkflows = {
  /** How the workflows have ended so far. */
  outcome: ResumedWorkflowsOutcome;
  /** The workflows in the order of the given ids. One that has not been read yet is undefined. */
  workflows: (WorkflowStatus | null | undefined)[];
};

/**
 * The workflows of a resume, as they are now. Each is read on its own and read again until it has
 * ended, so this is for a resume of a limited number of workflows and not for a large failure group.
 */
export const useResumedWorkflowsQuery = (
  org: string,
  env: string,
  app: string,
  workflowIds: string[],
): ResumedWorkflows => {
  const interval =
    workflowIds.length > TEST_BATCH_SIZE ? REFETCH_INTERVAL_MS : TEST_REFETCH_INTERVAL_MS;
  return useQueries({
    queries: workflowIds.map((workflowId) => ({
      queryKey: [QueryKey.AppWorkflow, org, env, app, workflowId],
      queryFn: ({ signal }: { signal: AbortSignal }) =>
        getWorkflowEngineResource<WorkflowStatus>(workflowPath(org, env, app, workflowId), signal),
      refetchInterval: (query: { state: { data?: WorkflowStatus | null } }) =>
        resumedWorkflowState(query.state.data) === 'active' ? interval : false,
      meta: { hideDefaultError: true },
    })),
    combine: (results) => {
      const workflows = results.map((result) => result.data);
      return { outcome: summarizeResumedWorkflows(workflows), workflows };
    },
  });
};
