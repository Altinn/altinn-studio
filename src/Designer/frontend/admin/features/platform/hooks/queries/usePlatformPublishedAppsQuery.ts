import type { UseQueryResult } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import { getAdminResource } from 'admin/features/apps/utils/getAdminResource';
import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';
import { platformPublishedAppsPath } from 'admin/features/platform/utils/apiPaths';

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
  });
};
