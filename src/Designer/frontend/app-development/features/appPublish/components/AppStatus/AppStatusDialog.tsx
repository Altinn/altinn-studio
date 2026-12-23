import { useId, useState, type ReactElement } from 'react';
import { Trans, useTranslation } from 'react-i18next';
import {
  StudioAlert,
  StudioButton,
  StudioDialog,
  StudioError,
  StudioHeading,
  StudioParagraph,
  StudioRadio,
  StudioRadioGroup,
} from '@designer/components';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useRepoDiffQuery } from 'app-shared/hooks/queries/useRepoDiffQuery';
import { FilePath } from 'app-shared/components/GiteaHeader/VersionControlButtons/components/FileChangesTable/FilePath/FilePath';
import { buildAppStatuses, type BuildAppStatus } from 'app-shared/types/AppStatus';
import type { OtherAppMetadataChanges } from 'app-shared/types/api/SetAppStatusPayload';
import { isOtherAppMetadataChangesError } from 'app-shared/utils/ApiErrorUtils';
import { useUpdateAppStatusMutation } from '../../../../hooks/mutations';
import { appStatusTextKeys } from '../utils';
import classes from './AppStatus.module.css';

const appMetadataFilePath = 'App/config/applicationmetadata.json';

export type AppStatusDialogProps = {
  open: boolean;
  onClose: () => void;
  currentStatus: BuildAppStatus | undefined;
};

export function AppStatusDialog({
  open,
  onClose,
  currentStatus,
}: AppStatusDialogProps): ReactElement {
  const { t } = useTranslation();
  const headingId = useId();

  return (
    <StudioDialog
      open={open}
      onClose={onClose}
      closeButton={t('general.close')}
      aria-labelledby={headingId}
      data-color-scheme='light'
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('app_create_release.app_status_legend')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block>
        {open && <AppStatusForm currentStatus={currentStatus} onClose={onClose} />}
      </StudioDialog.Block>
    </StudioDialog>
  );
}

type AppStatusFormProps = Pick<AppStatusDialogProps, 'currentStatus' | 'onClose'>;

function AppStatusForm({ currentStatus, onClose }: AppStatusFormProps): ReactElement {
  const { t } = useTranslation();
  const radioGroupName = useId();
  const [selectedStatus, setSelectedStatus] = useState<BuildAppStatus | undefined>(currentStatus);
  const { mutate: updateAppStatus, isPending, error } = useUpdateAppStatusMutation();

  const save = (otherChanges?: OtherAppMetadataChanges) => {
    if (!selectedStatus) return;
    updateAppStatus({ status: selectedStatus, otherChanges }, { onSuccess: onClose });
  };

  if (isOtherAppMetadataChangesError(error) && selectedStatus) {
    return (
      <OtherChanges
        currentStatus={currentStatus}
        selectedStatus={selectedStatus}
        isPending={isPending}
        onSave={save}
        onCancel={onClose}
      />
    );
  }

  return (
    <div className={classes.form}>
      <StudioRadioGroup
        legend={t('app_create_release.app_status_choose')}
        description={t('app_create_release.app_status_description')}
      >
        {buildAppStatuses.map((status) => (
          <StudioRadio
            key={status}
            name={radioGroupName}
            value={status}
            label={t(appStatusTextKeys[status])}
            checked={selectedStatus === status}
            onChange={() => setSelectedStatus(status)}
          />
        ))}
      </StudioRadioGroup>
      <div className={classes.buttons}>
        <StudioButton
          onClick={() => save()}
          disabled={!selectedStatus || selectedStatus === currentStatus || isPending}
        >
          {t('app_create_release.app_status_save')}
        </StudioButton>
        <StudioButton variant='secondary' onClick={onClose}>
          {t('general.cancel')}
        </StudioButton>
      </div>
    </div>
  );
}

type OtherChangesProps = {
  currentStatus: BuildAppStatus | undefined;
  selectedStatus: BuildAppStatus;
  isPending: boolean;
  onSave: (otherChanges: OtherAppMetadataChanges) => void;
  onCancel: () => void;
};

function OtherChanges({
  currentStatus,
  selectedStatus,
  isPending,
  onSave,
  onCancel,
}: OtherChangesProps): ReactElement {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { data: repoDiff, status: repoDiffStatus, refetch } = useRepoDiffQuery(org, app);
  const canChoose = repoDiffStatus === 'success' && !isPending;

  return (
    <div className={classes.form}>
      <StudioAlert data-color='warning'>
        <StudioHeading data-size='xs'>
          {t('app_create_release.app_status_other_changes_heading')}
        </StudioHeading>
        <StudioParagraph>
          {t('app_create_release.app_status_other_changes_message')}
        </StudioParagraph>
      </StudioAlert>
      <StudioParagraph>
        <Trans
          i18nKey={
            currentStatus
              ? 'app_create_release.app_status_change_summary'
              : 'app_create_release.app_status_set_summary'
          }
          values={{
            from: currentStatus && t(appStatusTextKeys[currentStatus]),
            to: t(appStatusTextKeys[selectedStatus]),
          }}
          components={{ strong: <strong /> }}
          shouldUnescape
        />
      </StudioParagraph>
      <FilePath
        filePath={appMetadataFilePath}
        diff={repoDiff?.[appMetadataFilePath]}
        repoDiffStatus={repoDiffStatus}
      />
      {repoDiffStatus === 'error' && (
        <StudioError>
          <StudioParagraph>
            {t('sync_header.show_changes_modal.repo_diff_error_title')}
          </StudioParagraph>
          <StudioButton variant='tertiary' onClick={() => refetch()}>
            {t('general.try_again')}
          </StudioButton>
        </StudioError>
      )}
      <div className={classes.buttons}>
        <StudioButton onClick={() => onSave('Include')} disabled={!canChoose}>
          {t('app_create_release.app_status_include_other_changes')}
        </StudioButton>
        <StudioButton variant='secondary' onClick={() => onSave('Discard')} disabled={!canChoose}>
          {t('app_create_release.app_status_discard_other_changes')}
        </StudioButton>
        <StudioButton variant='tertiary' onClick={onCancel}>
          {t('general.cancel')}
        </StudioButton>
      </div>
    </div>
  );
}
