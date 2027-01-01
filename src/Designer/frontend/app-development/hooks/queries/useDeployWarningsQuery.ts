import type { UseQueryResult } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { DeployWarnings } from 'app-shared/types/api/DeployWarnings';

/**
 * Asks what the user should know before deploying the release to the environment. Nothing is kept once the component
 * that asks is gone, and closing it cancels a check that has not answered, so each deploy confirmation compares with
 * what runs in the environment then.
 * @param appDeployedVersion The version that runs in the environment. A deploy that changes it asks again.
 */
export const useDeployWarningsQuery = (
  owner: string,
  app: string,
  envName: string,
  tagName: string,
  appDeployedVersion: string | undefined,
): UseQueryResult<DeployWarnings> => {
  const { getDeployWarnings } = useServicesContext();
  return useQuery<DeployWarnings>({
    queryKey: [QueryKey.DeployWarnings, owner, app, envName, tagName, appDeployedVersion],
    queryFn: ({ signal }) => getDeployWarnings(owner, app, tagName, envName, signal),
    enabled: !!tagName,
    gcTime: 0,
    // Without the warnings, the confirmation shows as it did before them, so a failed check needs no error message.
    meta: { hideDefaultError: true },
  });
};
