import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import type { SetAppStatusPayload } from 'app-shared/types/api/SetAppStatusPayload';
import { QueryKey } from 'app-shared/types/QueryKey';
import { isOtherAppMetadataChangesError } from 'app-shared/utils/ApiErrorUtils';

export const useUpdateAppStatusMutation = () => {
  const queryClient = useQueryClient();
  const { org, app } = useStudioEnvironmentParams();
  const { updateAppStatus } = useServicesContext();

  return useMutation({
    mutationFn: (payload: SetAppStatusPayload) => updateAppStatus(org, app, payload),
    // Saving the status commits and pushes applicationmetadata.json
    onSuccess: () =>
      Promise.all(
        [
          QueryKey.AppStatus,
          QueryKey.AppMetadata,
          QueryKey.AppValidation,
          QueryKey.BranchStatus,
          QueryKey.RepoStatus,
          QueryKey.RepoDiff,
        ].map((key) => queryClient.invalidateQueries({ queryKey: [key, org, app] })),
      ),
    meta: {
      // The status dialog asks what to do with the other changes.
      hideDefaultError: isOtherAppMetadataChangesError,
    },
  });
};
