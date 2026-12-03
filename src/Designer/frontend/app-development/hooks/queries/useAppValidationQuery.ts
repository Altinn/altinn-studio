import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import type { UseQueryResult } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { KeyValuePairs } from 'app-shared/types/KeyValuePairs';

export type AppValidationResult = {
  isValid: boolean;
  errors: KeyValuePairs<string[]>;
};

export type AppValidationQueryOptions = {
  enabled?: boolean;
  // Whether mounting this reader fetches again after a request failed and there is no result. Only a component that
  // the user opens on purpose may set it: one that mounts because a request is running would repeat a failure
  // endlessly.
  retryOnMount?: boolean;
};

export const useAppValidationQuery = (
  org: string,
  app: string,
  { enabled = true, retryOnMount = false }: AppValidationQueryOptions = {},
): UseQueryResult<AppValidationResult> => {
  const { getAppValidation } = useServicesContext();

  return useQuery({
    queryKey: [QueryKey.AppValidation, org, app],
    queryFn: () => getAppValidation(org, app),
    // Changes to the app invalidate this query, so a cached result stays good for a while.
    staleTime: 1000 * 30,
    retryOnMount,
    enabled,
  });
};
