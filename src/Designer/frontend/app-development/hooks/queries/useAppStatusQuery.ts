import { useQuery } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import type { AppStatusResponse } from 'app-shared/types/api/AppStatusResponse';

export const useAppStatusQuery = () => {
  const { org, app } = useStudioEnvironmentParams();
  const { getAppStatus } = useServicesContext();

  return useQuery<AppStatusResponse>({
    queryKey: [QueryKey.AppStatus, org, app],
    queryFn: () => getAppStatus(org, app),
  });
};
