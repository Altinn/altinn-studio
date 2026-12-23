import { useEffect, useId, useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioTextarea,
} from '@designer/components';
import { useRepoStatusQuery } from 'app-shared/hooks/queries';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { useGiteaHeaderContext } from '../../../context/GiteaHeaderContext';
import { useVersionControlButtonsContext } from '../../context';
import { hasChangesToShare } from '../../utils/repoStatus';
import { FileChangesInfoModal } from '../FileChangesInfoModal';
import { GiteaFetchCompleted } from '../GiteaFetchCompleted';
import { SyncLoadingIndicator } from '../SyncLoadingIndicator';
import classes from './ShareChangesDialog.module.css';

export type ShareChangesDialogProps = {
  open: boolean;
  onClose: () => void;
};

export function ShareChangesDialog({ open, onClose }: ShareChangesDialogProps): ReactElement {
  const { t } = useTranslation();
  const { hasMergeConflict } = useVersionControlButtonsContext();
  const headingId = useId();
  // The form unmounts when the dialog closes, so the description is kept here until the changes are shared.
  const [commitMessage, setCommitMessage] = useState('');

  useEffect(() => {
    if (open && hasMergeConflict) onClose();
  }, [open, hasMergeConflict, onClose]);

  return (
    <StudioDialog
      open={open}
      onClose={onClose}
      closedby='any'
      closeButton={t('general.close')}
      aria-labelledby={headingId}
      data-color-scheme='light'
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('sync_header.changes_to_share')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block>
        {open && (
          <ShareChangesForm
            commitMessage={commitMessage}
            onCommitMessageChange={setCommitMessage}
            onClose={onClose}
          />
        )}
      </StudioDialog.Block>
    </StudioDialog>
  );
}

type ShareChangesFormProps = Pick<ShareChangesDialogProps, 'onClose'> & {
  commitMessage: string;
  onCommitMessageChange: (commitMessage: string) => void;
};

function ShareChangesForm({
  commitMessage,
  onCommitMessageChange,
  onClose,
}: ShareChangesFormProps): ReactElement {
  const { t } = useTranslation();
  const { isLoading, setIsLoading, commitAndPushChanges, onBeforeShare } =
    useVersionControlButtonsContext();
  const { owner, repoName } = useGiteaHeaderContext();
  const { refetch: refetchRepoStatus } = useRepoStatusQuery(owner, repoName);
  const [preparedStatus, setPreparedStatus] = useState<RepoStatus>();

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
    const isShared = await commitAndPushChanges(commitMessage);
    if (isShared) onCommitMessageChange('');
    onClose();
  };

  if (isLoading || !preparedStatus) {
    return <SyncLoadingIndicator heading={t('sync_header.controlling_service_status')} />;
  }

  if (!hasChangesToShare(preparedStatus)) {
    return <GiteaFetchCompleted heading={t('sync_header.nothing_to_push')} />;
  }

  return (
    <div className={classes.form}>
      <StudioParagraph>{t('sync_header.describe_and_validate_sub_message')}</StudioParagraph>
      <FileChangesInfoModal fileChanges={preparedStatus.contentStatus} />
      <StudioTextarea
        label={t('sync_header.describe_changes_made')}
        value={commitMessage}
        onChange={(event) => onCommitMessageChange(event.target.value)}
        rows={4}
      />
      <StudioButton className={classes.shareButton} onClick={share}>
        {t('sync_header.describe_and_validate_btnText')}
      </StudioButton>
    </div>
  );
}
