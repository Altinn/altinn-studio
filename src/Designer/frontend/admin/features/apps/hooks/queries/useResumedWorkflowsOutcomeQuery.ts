import { useQueries } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { workflowPath } from 'admin/features/apps/utils/apiPaths';
import type { ResumedWorkflowsOutcome } from 'admin/features/apps/utils/failureGroups';
import { summarizeResumedWorkflows } from 'admin/features/apps/utils/failureGroups';
import { getWorkflowEngineResource } from 'admin/features/apps/utils/workflowEngineRequests';
import { ACTIVE_WORKFLOW_STATUSES } from 'admin/features/apps/utils/workflowRefetch';

const RESUMED_WORKFLOW_REFETCH_INTERVAL_MS = 2_000;

/**
 * How the workflows of a test have ended so far. Each is read on its own and read again until it
 * has ended, so this is for the few workflows of a test and not for a whole failure group.
 */
export const useResumedWorkflowsOutcomeQuery = (
  org: string,
  env: string,
  app: string,
  workflowIds: string[],
): ResumedWorkflowsOutcome => {
  return useQueries({
    queries: workflowIds.map((workflowId) => ({
      queryKey: [QueryKey.AppWorkflow, org, env, app, workflowId],
      queryFn: ({ signal }: { signal: AbortSignal }) =>
        getWorkflowEngineResource<WorkflowStatus>(workflowPath(org, env, app, workflowId), signal),
      refetchInterval: (query: { state: { data?: WorkflowStatus | null } }) => {
        const status = query.state.data?.overallStatus;
        return status === undefined || ACTIVE_WORKFLOW_STATUSES.includes(status)
          ? RESUMED_WORKFLOW_REFETCH_INTERVAL_MS
          : false;
      },
      meta: { hideDefaultError: true },
    })),
    combine: (results) => summarizeResumedWorkflows(results.map((result) => result.data)),
  });
};
