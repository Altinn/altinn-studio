import React from 'react';
import classes from './ResourcesRepoList.module.css';
import { RESOURCEADM_BASENAME } from 'app-shared/constants';
import { RepositoryType } from 'app-shared/types/global';
import { getSharedRepositoryName } from 'app-shared/utils/repository';
import { useSelectedContext } from 'dashboard/hooks/useSelectedContext';
import { FilterableResourceTable } from 'resourceadm/components/FilterableResourceTable';
import { useGetResourceListQuery } from 'resourceadm/hooks/queries/useGetResourceListQuery';
import { getResourceDashboardURL, getResourcePageURL } from 'resourceadm/utils/urlUtils';
import { getReposLabel } from 'dashboard/utils/repoUtils';
import type { Organization } from 'app-shared/types/Organization';
import { useTranslation } from 'react-i18next';
import { StudioLink, StudioSpinner, StudioHeading, StudioAlert } from '@designer/components';
import { useSearchReposQuery } from 'dashboard/hooks/queries';
import type { User } from 'app-shared/types/Repository';
import { getUidFilter } from 'dashboard/utils/filterUtils';

type ResourcesRepoListProps = {
  user: User;
  organizations: Organization[];
  includeArchived?: boolean;
};

export const ResourcesRepoList = ({
  user,
  organizations,
  includeArchived = false,
}: ResourcesRepoListProps): React.ReactNode => {
  const { t } = useTranslation();
  const selectedContext = useSelectedContext();
  const repo = getSharedRepositoryName(selectedContext, RepositoryType.Resources);

  const uid = getUidFilter({
    selectedContext,
    userId: user.id,
    organizations,
  });

  // check if the -resources repo exists before attempting to load resources and render <ResourceTable>
  const { data: resourcesRepos } = useSearchReposQuery({
    uid: uid as number,
    keyword: repo,
    page: 1,
    includeArchived,
  });
  const hasResourcesRepo = !!resourcesRepos?.data.some((repository) => repository.name === repo);

  const {
    data: resourceListData,
    isLoading: isLoadingResourceList,
    isError: isResourceListError,
  } = useGetResourceListQuery(selectedContext, !hasResourcesRepo);

  if (!hasResourcesRepo) {
    return null;
  }

  if (isResourceListError) {
    return <StudioAlert data-color='danger'>{t('dashboard.resource_list_load_error')}</StudioAlert>;
  }

  return (
    <div>
      <StudioHeading level={2} data-size='md' spacing>
        {getReposLabel({
          selectedContext,
          orgs: organizations,
          t,
          isResourcesRepo: true,
        })}
      </StudioHeading>
      <StudioLink href={`${RESOURCEADM_BASENAME}${getResourceDashboardURL(selectedContext, repo)}`}>
        {t('dashboard.go_to_resources')}
      </StudioLink>
      {isLoadingResourceList ? (
        <StudioSpinner aria-hidden spinnerTitle={t('dashboard.loading_resource_list')} />
      ) : (
        <div className={classes.tableWrapper} data-testid='resource-table-wrapper'>
          <FilterableResourceTable
            list={resourceListData ?? []}
            headingLevel={3}
            onClickEditResource={(id: string) => {
              // we have to do a hard navigation (without react-router) to load the correct script files
              const resourceUrl = getResourcePageURL(selectedContext, repo, id, 'about');
              window.location.assign(`${RESOURCEADM_BASENAME}${resourceUrl}`);
            }}
          />
        </div>
      )}
    </div>
  );
};
