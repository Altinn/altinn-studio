import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import type { CreateReleasePayload } from 'app-shared/types/api/CreateReleasePayload';
import { QueryKey } from 'app-shared/types/QueryKey';
import { isReleaseRefusedError } from 'app-shared/utils/ApiErrorUtils';

export const useCreateReleaseMutation = (owner, app) => {
  const queryClient = useQueryClient();
  const { createRelease } = useServicesContext();
  return useMutation({
    mutationFn: (payload: CreateReleasePayload) => createRelease(owner, app, payload),
    onSuccess: () =>
      queryClient.invalidateQueries({ queryKey: [QueryKey.AppReleases, owner, app] }),
    meta: {
      // The release form lists why Studio refused the release.
      hideDefaultError: isReleaseRefusedError,
    },
  });
};
