import type { UseQueryResult } from '@tanstack/react-query';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import { getAdminResource } from 'admin/features/apps/utils/getAdminResource';
import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';
import { platformPublishedAppsPath } from 'admin/features/platform/utils/apiPaths';

const ENVIRONMENT_KEY_INDEX = 1;

export const usePlatformPublishedAppsQuery = (
  environment: string,
  months: number,
): UseQueryResult<PlatformPublishedApps> => {
  return useQuery<PlatformPublishedApps>({
    queryKey: [QueryKey.PlatformPublishedApps, environment, months],
    queryFn: async ({ signal }) =>
      await getAdminResource<PlatformPublishedApps>(
        platformPublishedAppsPath(environment, months),
        {
          signal,
        },
      ),
    // Changing the period keeps the page in place while the new period loads. Another environment is another
    // tab, which shows its own loading state.
    placeholderData: (previousData, previousQuery) =>
      previousQuery?.queryKey[ENVIRONMENT_KEY_INDEX] === environment
        ? keepPreviousData(previousData)
        : undefined,
    // The page shows the error in place.
    meta: { hideDefaultError: true },
  });
};
