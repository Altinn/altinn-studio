import type { UseQueryResult } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { DeployWarnings } from 'app-shared/types/api/DeployWarnings';

/**
 * Asks what the user should know before deploying the release to the environment. Nothing is kept once the component
 * that asks is gone, so each deploy confirmation compares with what runs in the environment then.
 */
export const useDeployWarningsQuery = (
  owner: string,
  app: string,
  envName: string,
  tagName: string,
): UseQueryResult<DeployWarnings> => {
  const { getDeployWarnings } = useServicesContext();
  return useQuery<DeployWarnings>({
    queryKey: [QueryKey.DeployWarnings, owner, app, envName, tagName],
    queryFn: () => getDeployWarnings(owner, app, tagName, envName),
    enabled: !!tagName,
    gcTime: 0,
    // Without the warnings, the confirmation shows as it did before them, so a failed check needs no error message.
    meta: { hideDefaultError: true },
  });
};
