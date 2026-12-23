import { useParams } from 'react-router-dom';
import { RepositoryType } from 'app-shared/types/global';
import { getSharedRepositoryName } from 'app-shared/utils/repository';

interface ResourceAdminUrlParams {
  org: string;
  app: string;
  env?: string;
  resourceId?: string;
  accessListId?: string;
  pageType?: string;
}

export const useUrlParams = (): Readonly<ResourceAdminUrlParams> => {
  const params = useParams();

  return {
    org: params.org,
    app: getSharedRepositoryName(params.org, RepositoryType.Resources),
    env: params.env,
    resourceId: params.resourceId,
    accessListId: params.accessListId,
    pageType: params.pageType,
  };
};
