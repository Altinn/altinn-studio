import { useState } from 'react';
import classes from './CreateRelease.module.css';
import type { ChangeEvent, ReactElement } from 'react';
import { versionNameValid } from './utils';
import { useBranchStatusQuery, useAppReleasesQuery, useOrgListQuery } from '../../../hooks/queries';
import { useCreateReleaseMutation } from '../../../hooks/mutations';
import { useGetSelectedScopesQuery } from '../../../hooks/queries/useGetSelectedScopesQuery';
import { Trans, useTranslation } from 'react-i18next';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { FormField } from 'app-shared/components/FormField';
import {
  StudioAlert,
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioTextarea,
  StudioTextfield,
} from '@designer/components';
import { useAppValidationQuery } from 'app-development/hooks/queries/useAppValidationQuery';
import { AppValidationDialog } from 'app-shared/components/AppValidationDialog/AppValidationDialog';
import { appHasCriticalValidationErrors } from 'app-shared/utils/appValidationUtils';
import { useAppVersionQuery } from 'app-shared/hooks/queries';
import { hasDefaultMaskinportenScopes } from 'app-development/utils/maskinportenScopes';
import { isVersionAtLeast } from 'app-development/utils/versionUtils';
import { isServiceOwnerOrg } from 'app-development/utils/serviceOwnerOrgUtils';

export type CreateReleaseProps = {
  branchName: string;
};

export function CreateRelease({ branchName }: CreateReleaseProps) {
  const { org, app } = useStudioEnvironmentParams();
  const [tagName, setTagName] = useState<string>('');
  const [body, setBody] = useState<string>('');
  const { data: releases = [] } = useAppReleasesQuery(org, app);
  const { data: appVersion } = useAppVersionQuery(org, app);
  const { data: orgs = {} } = useOrgListQuery();
  const repoOwnerIsServiceOwner = isServiceOwnerOrg(orgs, org);
  const { data: selectedMaskinportenScopes } = useGetSelectedScopesQuery(repoOwnerIsServiceOwner);
  const { refetch: getBranchStatus } = useBranchStatusQuery(org, app, branchName);
  const { t } = useTranslation();

  const handleTagNameChange = (e: ChangeEvent<HTMLInputElement>) =>
    setTagName(e.currentTarget.value.toLowerCase());

  const handleBodyChange = (e: ChangeEvent<HTMLTextAreaElement>) => setBody(e.currentTarget.value);

  const mutation = useCreateReleaseMutation(org, app);
  const handleBuildVersionClick = async () => {
    if (versionNameValid(releases, tagName) && tagName !== '') {
      const { data: newBranchStatus, isError } = await getBranchStatus();
      if (isError || !newBranchStatus) {
        return;
      }
      mutation.mutate({
        tagName,
        name: tagName,
        body,
        targetCommitish: newBranchStatus.commit.id,
        branch: branchName,
      });
      setTagName('');
      setBody('');
    }
  };

  const validVersionName = tagName && versionNameValid(releases, tagName);
  const canBuild = validVersionName;
  const shouldShowMaskinportenScopesNotice =
    appVersion !== undefined &&
    repoOwnerIsServiceOwner &&
    selectedMaskinportenScopes !== undefined &&
    isVersionAtLeast(appVersion.backendVersion, 9, 0, 0) &&
    !hasDefaultMaskinportenScopes(selectedMaskinportenScopes);

  return (
    <div className={classes.createReleaseForm}>
      <AppValidationAlert org={org} app={app} />
      {shouldShowMaskinportenScopesNotice && (
        <StudioAlert data-color='info'>
          <StudioParagraph>{t('app_create_release.maskinporten_scopes_auto_add')}</StudioParagraph>
        </StudioAlert>
      )}
      <FormField
        value={tagName}
        customValidationRules={(value: string) => {
          const trimmedValue = value.trim().toLowerCase();
          if (releases.some((release) => release.tagName.toLowerCase() === trimmedValue)) {
            return t('app_create_release.release_version_number_already_exists');
          }
          return versionNameValid(releases, trimmedValue)
            ? ''
            : t('app_create_release.release_version_number_validation');
        }}
        customValidationMessages={(errorCode) => errorCode}
        renderField={({ fieldProps }) => (
          <div className={classes.releaseVersionInput}>
            <StudioTextfield
              {...fieldProps}
              label={t('app_create_release.release_version_number')}
              onChange={handleTagNameChange}
              autoComplete='off'
            />
          </div>
        )}
      />
      <FormField
        value={body}
        renderField={({ fieldProps }) => (
          <StudioTextarea
            {...fieldProps}
            label={t('app_create_release.release_description')}
            value={body}
            onChange={handleBodyChange}
            rows={4}
          />
        )}
      />
      <div>
        <StudioButton onClick={handleBuildVersionClick} disabled={!canBuild}>
          {t('app_create_release.build_version')}
        </StudioButton>
      </div>
    </div>
  );
}

type AppValidationAlertProps = {
  org: string;
  app: string;
};

function AppValidationAlert({ org, app }: AppValidationAlertProps): ReactElement | null {
  const { t } = useTranslation();
  // The user opens this page on purpose before publishing, and no validation request mounts it, so it may retry a
  // validation that failed.
  const {
    data: validationResult,
    dataUpdatedAt: validationUpdatedAt,
    isError: validationFailed,
    isFetching: isValidating,
    refetch: refetchValidation,
  } = useAppValidationQuery(org, app, { retryOnMount: true });

  // A failure replaces an earlier result, which may no longer be true after the change that made validation fail.
  if (validationFailed) {
    return (
      <StudioAlert data-color='warning'>
        <StudioParagraph>{t('app_create_release.validation_failed')}</StudioParagraph>
        <StudioButton
          variant='secondary'
          loading={isValidating}
          onClick={() => refetchValidation()}
        >
          {t('app_create_release.validation_failed_retry')}
        </StudioButton>
      </StudioAlert>
    );
  }
  if (!validationResult || validationResult.isValid) return null;

  const hasCriticalErrors = appHasCriticalValidationErrors(
    Object.keys(validationResult.errors ?? {}),
  );
  const { color, headingKey, messageKey } = hasCriticalErrors ? criticalAlert : warningAlert;
  return (
    <StudioAlert data-color={color}>
      <StudioHeading data-size='xs'>{t(headingKey)}</StudioHeading>
      <StudioDialog.TriggerContext>
        <Trans i18nKey={messageKey}>
          <StudioDialog.Trigger
            className={classes.validationDialogTrigger}
            variant='tertiary'
          ></StudioDialog.Trigger>
        </Trans>
        <AppValidationDialog
          validationResult={validationResult}
          validationUpdatedAt={validationUpdatedAt}
        />
      </StudioDialog.TriggerContext>
    </StudioAlert>
  );
}

const criticalAlert = {
  color: 'danger',
  headingKey: 'app_create_release.validation_errors',
  messageKey: 'app_create_release.validation_error_message',
} as const;

const warningAlert = {
  color: 'warning',
  headingKey: 'app_create_release.validation_warning',
  messageKey: 'app_create_release.validation_warning_message',
} as const;
