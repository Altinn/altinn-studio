import { useId, useState } from 'react';
import classes from './CreateRelease.module.css';
import type { ChangeEvent } from 'react';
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
  StudioRadio,
  StudioRadioGroup,
  StudioTextarea,
  StudioTextfield,
} from '@designer/components';
import { useAppValidationQuery } from 'app-development/hooks/queries/useAppValidationQuery';
import { AppValidationDialog } from 'app-shared/components/AppValidationDialog/AppValidationDialog';
import { appHasCriticalValidationErrors } from 'app-shared/utils/appValidationUtils';
import { useAppMetadataQuery, useAppVersionQuery } from 'app-shared/hooks/queries';
import {
  buildAppStatuses,
  isBuildAppStatus,
  type BuildAppStatus,
} from 'app-shared/types/AppStatus';
import type { StatusOption } from 'app-shared/types/ApplicationMetadata';
import { hasDefaultMaskinportenScopes } from 'app-development/utils/maskinportenScopes';
import { isVersionAtLeast } from 'app-development/utils/versionUtils';
import { isServiceOwnerOrg } from 'app-development/utils/serviceOwnerOrgUtils';
import { isReleaseRefusedError } from 'app-shared/utils/ApiErrorUtils';
import { ReleaseRefusal } from './ReleaseRefusal';

export type CreateReleaseProps = {
  branchName: string;
};
const appStatusTextKeys: Record<BuildAppStatus, string> = {
  UnderDevelopment: 'app_create_release.app_status_under_development',
  Completed: 'app_create_release.app_status_completed',
};

const getDefaultAppStatus = (committedAppStatus: StatusOption | undefined): BuildAppStatus =>
  isBuildAppStatus(committedAppStatus) ? committedAppStatus : 'UnderDevelopment';

export function CreateRelease({ branchName }: CreateReleaseProps) {
  const { org, app } = useStudioEnvironmentParams();
  const [tagName, setTagName] = useState<string>('');
  const [body, setBody] = useState<string>('');
  const [selectedAppStatus, setSelectedAppStatus] = useState<BuildAppStatus | undefined>();
  const appStatusRadioGroupName = useId();
  const { data: appMetadata } = useAppMetadataQuery(org, app);
  // Until the metadata has loaded, the status the app already has is unknown, and building would send the default
  const appStatusIsLoaded = appMetadata !== undefined;
  const appStatus = selectedAppStatus ?? getDefaultAppStatus(appMetadata?.status);
  const { data: releases = [] } = useAppReleasesQuery(org, app);
  const { data: appVersion } = useAppVersionQuery(org, app);
  const { data: orgs = {} } = useOrgListQuery();
  const repoOwnerIsServiceOwner = isServiceOwnerOrg(orgs, org);
  const { data: selectedMaskinportenScopes } = useGetSelectedScopesQuery(repoOwnerIsServiceOwner);
  const { refetch: getBranchStatus } = useBranchStatusQuery(org, app, branchName);
  const { data: appValidationResult } = useAppValidationQuery(org, app);
  const { t } = useTranslation();

  const handleTagNameChange = (e: ChangeEvent<HTMLInputElement>) =>
    setTagName(e.currentTarget.value.toLowerCase());

  const handleBodyChange = (e: ChangeEvent<HTMLTextAreaElement>) => setBody(e.currentTarget.value);

  const mutation = useCreateReleaseMutation(org, app);
  const clearForm = () => {
    setTagName('');
    setBody('');
    setSelectedAppStatus(undefined);
  };
  const handleBuildVersionClick = async () => {
    if (versionNameValid(releases, tagName) && tagName !== '' && appStatusIsLoaded) {
      const { data: newBranchStatus, isError } = await getBranchStatus();
      if (isError || !newBranchStatus) {
        return;
      }
      mutation.mutate(
        {
          tagName,
          name: tagName,
          body,
          targetCommitish: newBranchStatus.commit.id,
          branch: branchName,
          appStatus,
        },
        {
          // A refused release keeps what was written, to build once the files are fixed.
          onSuccess: clearForm,
          onError: (error) => {
            if (!isReleaseRefusedError(error)) {
              clearForm();
            }
          },
        },
      );
    }
  };

  const appHasCriticalErrors = appHasCriticalValidationErrors(
    Object.keys(appValidationResult?.errors ?? {}),
  );
  const validVersionName = tagName && versionNameValid(releases, tagName);
  // One build at a time, since the form shows only the latest refusal.
  const canBuild = validVersionName && appStatusIsLoaded && !mutation.isPending;
  const shouldShowMaskinportenScopesNotice =
    appVersion !== undefined &&
    repoOwnerIsServiceOwner &&
    selectedMaskinportenScopes !== undefined &&
    isVersionAtLeast(appVersion.backendVersion, 9, 0, 0) &&
    !hasDefaultMaskinportenScopes(selectedMaskinportenScopes);

  return (
    <div className={classes.createReleaseForm}>
      {isReleaseRefusedError(mutation.error) && <ReleaseRefusal error={mutation.error} />}
      {appValidationResult?.isValid === false && appHasCriticalErrors && (
        <StudioAlert data-color='danger'>
          <StudioHeading data-size='xs'>{t('app_create_release.validation_errors')}</StudioHeading>
          <StudioDialog.TriggerContext>
            <Trans i18nKey='app_create_release.validation_error_message'>
              <StudioDialog.Trigger
                className={classes.validationDialogTrigger}
                variant='tertiary'
              ></StudioDialog.Trigger>
            </Trans>
            <AppValidationDialog />
          </StudioDialog.TriggerContext>
        </StudioAlert>
      )}
      {appValidationResult?.isValid === false && !appHasCriticalErrors && (
        <StudioAlert data-color='warning'>
          <StudioHeading data-size='xs'>{t('app_create_release.validation_warning')}</StudioHeading>
          <StudioDialog.TriggerContext>
            <Trans i18nKey='app_create_release.validation_warning_message'>
              <StudioDialog.Trigger
                className={classes.validationDialogTrigger}
                variant='tertiary'
              ></StudioDialog.Trigger>
            </Trans>
            <AppValidationDialog />
          </StudioDialog.TriggerContext>
        </StudioAlert>
      )}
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
      <StudioRadioGroup
        legend={t('app_create_release.app_status_legend')}
        description={t('app_create_release.app_status_description')}
      >
        {buildAppStatuses.map((status) => (
          <StudioRadio
            key={status}
            name={appStatusRadioGroupName}
            value={status}
            label={t(appStatusTextKeys[status])}
            checked={appStatusIsLoaded && appStatus === status}
            disabled={!appStatusIsLoaded}
            onChange={() => setSelectedAppStatus(status)}
          />
        ))}
      </StudioRadioGroup>
      <div>
        <StudioButton onClick={handleBuildVersionClick} disabled={!canBuild}>
          {t('app_create_release.build_version')}
        </StudioButton>
      </div>
    </div>
  );
}
