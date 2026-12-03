import type { ReactElement } from 'react';
import classes from './SubHeader.module.css';
import { getRepositoryType } from 'app-shared/utils/repository';
import { GiteaHeader } from 'app-shared/components/GiteaHeader';
import { SettingsPageButton } from './SettingsPageButton';
import { RepositoryType } from 'app-shared/types/global';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { usePreviewContext } from 'app-shared/contexts/PreviewContext';
import { PreviewButton } from './PreviewButton';
import { usePageHeaderContext } from 'app-development/contexts/PageHeaderContext';
import { StudioButton } from '@designer/components';
import { useNavigate } from 'react-router-dom';
import { ArrowLeftIcon } from '@designer/icons';
import { useTranslation } from 'react-i18next';
import { ProblemStatusIndicator } from './ProblemStatusIndicator';
import { useAppValidationQuery } from 'app-development/hooks/queries/useAppValidationQuery';
import { useGenerateDataModelsBeforeShare } from 'app-development/features/appBuilder/useGenerateDataModelsBeforeShare';

export type SubHeaderProps = {
  hasRepoError?: boolean;
};

export const SubHeader = ({ hasRepoError }: SubHeaderProps): ReactElement => {
  const { org, app } = useStudioEnvironmentParams();
  const repositoryType = getRepositoryType(org, app);
  const { doReloadPreview } = usePreviewContext();
  // App validation checks the app's metadata and process, which other repository types do not have.
  const isApp = repositoryType === RepositoryType.App;
  const {
    data: validationResult,
    dataUpdatedAt: validationUpdatedAt,
    refetch: refetchValidation,
    isFetching: isValidating,
    isError: validationFailed,
  } = useAppValidationQuery(org, app, { enabled: isApp });
  const generateDataModelsBeforeShare = useGenerateDataModelsBeforeShare(org, app);

  return (
    <GiteaHeader
      hasCloneModal
      leftComponent={<LeftContent repositoryType={repositoryType} />}
      rightContent={
        isApp && (
          <ProblemStatusIndicator
            validationResult={validationResult}
            validationUpdatedAt={validationUpdatedAt}
            isValidating={isValidating}
            validationFailed={validationFailed}
            onRevalidate={() => refetchValidation()}
          />
        )
      }
      hasRepoError={hasRepoError}
      onPullSuccess={doReloadPreview}
      onBeforeShare={generateDataModelsBeforeShare}
      owner={org}
      repoName={app}
    />
  );
};

export type LeftContentProps = {
  repositoryType: RepositoryType;
};

export const LeftContent = ({ repositoryType }: LeftContentProps) => {
  const { returnTo } = usePageHeaderContext();
  const { t } = useTranslation();
  const navigate = useNavigate();
  if (repositoryType === RepositoryType.DataModels) {
    return null;
  }

  if (returnTo) {
    return (
      <StudioButton
        onClick={() => navigate(returnTo)}
        variant='tertiary'
        data-color='neutral'
        icon={<ArrowLeftIcon />}
      >
        {t(`header.returnTo.${returnTo}`)}
      </StudioButton>
    );
  }
  return <SubHeaderLeftContent />;
};

const SubHeaderLeftContent = () => {
  return (
    <div className={classes.buttonWrapper}>
      <SettingsPageButton />
      <PreviewButton />
    </div>
  );
};
