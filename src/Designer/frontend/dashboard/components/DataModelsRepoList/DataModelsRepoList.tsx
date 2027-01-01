import { RepoList } from '../RepoList';
import { getReposLabel } from '../../utils/repoUtils';
import { getUidFilter } from '../../utils/filterUtils';
import { useAugmentReposWithStarred } from '../../hooks/useAugmentReposWithStarred';
import { useTranslation } from 'react-i18next';
import type { User } from 'app-shared/types/Repository';
import type { Organization } from 'app-shared/types/Organization';
import { useSearchReposQuery } from 'dashboard/hooks/queries/useSearchReposQuery';
import { useSelectedContext } from 'dashboard/hooks/useSelectedContext';
import { StudioHeading } from '@designer/components';
import { useStarredReposQuery } from 'dashboard/hooks/queries';
import { RepositoryType } from 'app-shared/types/global';
import { sharedRepositorySuffixes } from 'app-shared/utils/repository';
import { TableSortStorageKey } from '../../types/TableSortStorageKey';

type DataModelsReposListProps = {
  user: User;
  organizations: Organization[];
  includeArchived?: boolean;
};
export const DataModelsReposList = ({
  user,
  organizations,
  includeArchived = false,
}: DataModelsReposListProps) => {
  const selectedContext = useSelectedContext();
  const { t } = useTranslation();

  const uid = getUidFilter({
    selectedContext,
    userId: user.id,
    organizations,
  });

  const { data: starredRepos = [], isPending: hasPendingStarredRepos } = useStarredReposQuery();
  const { data: dataModelRepos, isPending: hasPendingDataModels } = useSearchReposQuery({
    uid: uid as number,
    keyword: sharedRepositorySuffixes[RepositoryType.DataModels],
    includeArchived,
  });

  const dataModelsIncludingStarredData = useAugmentReposWithStarred({
    repos: dataModelRepos?.data,
    starredRepos,
  });

  if (!dataModelsIncludingStarredData.length) {
    return null;
  }

  return (
    <div>
      <StudioHeading level={2} data-size='md' spacing>
        {getReposLabel({ selectedContext, orgs: organizations, t, isDataModelsRepo: true })}
      </StudioHeading>
      <RepoList
        repos={dataModelsIncludingStarredData}
        isLoading={hasPendingDataModels || hasPendingStarredRepos}
        sortStorageKey={TableSortStorageKey.DataModelRepos}
      />
    </div>
  );
};
