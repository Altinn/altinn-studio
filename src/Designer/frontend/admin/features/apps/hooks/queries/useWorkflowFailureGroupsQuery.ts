import type { UseQueryResult } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { WorkflowFailureGroupListResponse } from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import { workflowFailureGroupsPath } from 'admin/features/apps/utils/apiPaths';
import { getWorkflowEngineResource } from 'admin/features/apps/utils/workflowEngineRequests';
import { refetchWhileActive } from 'admin/features/apps/utils/workflowRefetch';

/**
 * The app's failed workflows, grouped by how they failed. `null` when none has failed.
 *
 * `watchUntil` is a time the caller expects the groups to change before, such as while resumed
 * workflows are still being released. The query asks more often until then.
 *
 * Its errors are never toasted. The engine and the gateway roll out per cluster, so an environment
 * can lack this read, and the view that uses it then shows nothing.
 */
export const useWorkflowFailureGroupsQuery = (
  org: string,
  env: string,
  app: string,
  watchUntil?: number,
): UseQueryResult<WorkflowFailureGroupListResponse | null> => {
  return useQuery({
    queryKey: [QueryKey.AppWorkflowFailureGroups, org, env, app],
    queryFn: ({ signal }) =>
      getWorkflowEngineResource<WorkflowFailureGroupListResponse>(
        workflowFailureGroupsPath(org, env, app),
        signal,
      ),
    refetchInterval: () => refetchWhileActive(watchUntil !== undefined && Date.now() < watchUntil),
    meta: { hideDefaultError: true },
  });
};
