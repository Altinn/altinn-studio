import { getRepositoryEditUrl } from 'app-shared/utils/repository';
import { StudioLink, StudioTag } from '@designer/components';
import classes from './RepoNameWithLink.module.css';
import React from 'react';
import { useTranslation } from 'react-i18next';

type RepoNameWithLinkProps = {
  repoFullName: string;
  isArchived?: boolean;
};

export const RepoNameWithLink = ({
  repoFullName,
  isArchived = false,
}: RepoNameWithLinkProps): React.ReactElement => {
  const { t } = useTranslation();

  const [org, repoName] = repoFullName.split('/');
  const editUrl = getRepositoryEditUrl(org, repoName);

  return (
    <span className={classes.repoName}>
      <StudioLink
        className={classes.repoLink}
        href={editUrl}
        title={t('dashboard.edit_app', {
          appName: repoName,
        })}
      >
        {repoName}
      </StudioLink>
      {isArchived && (
        <StudioTag data-size='sm' data-color='neutral'>
          {t('dashboard.archived')}
        </StudioTag>
      )}
    </span>
  );
};
