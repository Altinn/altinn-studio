import { useEffect, useId, useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioTabs,
  StudioTextarea,
} from '@designer/components';
import { useRepoStatusQuery } from 'app-shared/hooks/queries';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { useGiteaHeaderContext } from '../../../context/GiteaHeaderContext';
import { useVersionControlButtonsContext } from '../../context';
import { hasChangesToShare } from '../../utils/repoStatus';
import { FileChangesTable } from '../FileChangesTable';
import { GiteaFetchCompleted } from '../GiteaFetchCompleted';
import { SyncLoadingIndicator } from '../SyncLoadingIndicator';
import classes from './ShareChangesDialog.module.css';

enum ShareChangesTab {
  Share = 'share',
  FileChanges = 'fileChanges',
}

export type ShareChangesDialogProps = {
  open: boolean;
  onClose: () => void;
};

export function ShareChangesDialog({ open, onClose }: ShareChangesDialogProps): ReactElement {
  const { t } = useTranslation();
  const { hasMergeConflict } = useVersionControlButtonsContext();
  const headingId = useId();

  useEffect(() => {
    if (open && hasMergeConflict) onClose();
  }, [open, hasMergeConflict, onClose]);

  return (
    <StudioDialog
      open={open}
      onClose={onClose}
      closeButton={t('general.close')}
      aria-labelledby={headingId}
      data-color-scheme='light'
      className={classes.dialog}
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('sync_header.describe_and_validate')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block>{open && <ShareChangesForm onClose={onClose} />}</StudioDialog.Block>
    </StudioDialog>
  );
}

type ShareChangesFormProps = Pick<ShareChangesDialogProps, 'onClose'>;

function ShareChangesForm({ onClose }: ShareChangesFormProps): ReactElement {
  const { t } = useTranslation();
  const { isLoading, setIsLoading, commitAndPushChanges, onBeforeShare } =
    useVersionControlButtonsContext();
  const { owner, repoName } = useGiteaHeaderContext();
  const { refetch: refetchRepoStatus } = useRepoStatusQuery(owner, repoName);
  const [preparedStatus, setPreparedStatus] = useState<RepoStatus>();
  const [commitMessage, setCommitMessage] = useState('');

  // The preparation runs each time the dialog opens, since it can change the files to share.
  useEffect(() => {
    const prepare = async () => {
      setIsLoading(true);
      try {
        await onBeforeShare?.();
      } catch (error) {
        // Sharing must still be possible when the preparation fails.
        console.error(error);
      }
      const { data } = await refetchRepoStatus();
      if (!data) return;
      setPreparedStatus(data);
      setIsLoading(false);
    };
    void prepare();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const share = async () => {
    await commitAndPushChanges(commitMessage);
    onClose();
  };

  if (isLoading || !preparedStatus) {
    return <SyncLoadingIndicator heading={t('sync_header.controlling_service_status')} />;
  }

  if (!hasChangesToShare(preparedStatus)) {
    return <GiteaFetchCompleted heading={t('sync_header.nothing_to_push')} />;
  }

  return (
    <StudioTabs defaultValue={ShareChangesTab.Share}>
      <StudioTabs.List>
        <StudioTabs.Tab value={ShareChangesTab.Share}>
          {t('sync_header.share_changes_tab')}
        </StudioTabs.Tab>
        <StudioTabs.Tab value={ShareChangesTab.FileChanges}>
          {t('sync_header.review_file_changes')}
        </StudioTabs.Tab>
      </StudioTabs.List>
      <StudioTabs.Panel value={ShareChangesTab.Share}>
        <div className={classes.form}>
          <StudioParagraph>{t('sync_header.describe_and_validate_sub_message')}</StudioParagraph>
          <StudioTextarea
            label={t('sync_header.describe_changes_made')}
            value={commitMessage}
            onChange={(event) => setCommitMessage(event.target.value)}
            rows={4}
          />
          <StudioButton className={classes.shareButton} onClick={share}>
            {t('sync_header.describe_and_validate_btnText')}
          </StudioButton>
        </div>
      </StudioTabs.Panel>
      <StudioTabs.Panel value={ShareChangesTab.FileChanges}>
        <FileChangesTable fileChanges={preparedStatus.contentStatus} />
      </StudioTabs.Panel>
    </StudioTabs>
  );
}
