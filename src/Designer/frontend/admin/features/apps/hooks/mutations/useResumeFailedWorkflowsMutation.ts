import type { UseMutationResult } from '@tanstack/react-query';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { post } from 'app-shared/utils/networking';
import { QueryKey } from 'app-shared/types/QueryKey';
import type {
  ResumeFailedWorkflowsRequest,
  ResumeFailedWorkflowsResponse,
} from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import { resumeFailedWorkflowsPath } from 'admin/features/apps/utils/apiPaths';
import type { ResumeGroupResult, ResumeTarget } from 'admin/features/apps/utils/failureGroups';
import { resumeFailureGroup } from 'admin/features/apps/utils/failureGroups';

export type ResumeFailureGroupVariables = {
  target: ResumeTarget;
  /** The `evaluatedAt` of the group list the operator was looking at. */
  failedBefore: string;
  /** How many to resume. Left out to resume all of the target. */
  limit?: number;
  perMinute?: number;
};

/**
 * Resume the failed workflows of one failure group, or of one message variant of it: as many as the
 * operator asked for, or all of them.
 *
 * The engine-backed lists for the app are invalidated however the run ends. A run that fails
 * partway has still resumed the workflows of the requests before the failure.
 */
export const useResumeFailedWorkflowsMutation = (
  org: string,
  env: string,
  app: string,
): UseMutationResult<ResumeGroupResult, unknown, ResumeFailureGroupVariables> => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({ target, failedBefore, limit, perMinute }: ResumeFailureGroupVariables) =>
      resumeFailureGroup(
        (request) =>
          post<ResumeFailedWorkflowsResponse, ResumeFailedWorkflowsRequest>(
            resumeFailedWorkflowsPath(org, env, app),
            request,
          ),
        target,
        failedBefore,
        limit,
        perMinute,
      ),
    onSettled: () =>
      Promise.all(
        [
          QueryKey.AppWorkflowFailureGroups,
          QueryKey.AppWorkflowProblems,
          QueryKey.AppInstancesWorkflowHealth,
          QueryKey.AppInstances,
        ].map((key) => queryClient.invalidateQueries({ queryKey: [key, org, env, app] })),
      ),
    meta: { hideDefaultError: true },
  });
};
