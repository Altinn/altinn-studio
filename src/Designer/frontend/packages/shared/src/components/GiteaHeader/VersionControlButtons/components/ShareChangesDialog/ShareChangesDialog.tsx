import { useEffect, useId, useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioTextarea,
} from '@designer/components';
import { useVersionControlButtonsContext } from '../../context';
import { hasChangesToShare } from '../../utils/repoStatus';
import { FileChangesInfoModal } from '../FileChangesInfoModal';
import { GiteaFetchCompleted } from '../GiteaFetchCompleted';
import { SyncLoadingIndicator } from '../SyncLoadingIndicator';
import classes from './ShareChangesDialog.module.css';

export type ShareChangesDialogProps = {
  open: boolean;
  /** Whether the files to share are being prepared. Sharing waits for it. */
  isPreparing: boolean;
  onClose: () => void;
};

export function ShareChangesDialog({
  open,
  isPreparing,
  onClose,
}: ShareChangesDialogProps): ReactElement {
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
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('sync_header.changes_to_share')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block>
        {open && <ShareChangesForm isPreparing={isPreparing} onClose={onClose} />}
      </StudioDialog.Block>
    </StudioDialog>
  );
}

type ShareChangesFormProps = Pick<ShareChangesDialogProps, 'isPreparing' | 'onClose'>;

function ShareChangesForm({ isPreparing, onClose }: ShareChangesFormProps): ReactElement {
  const { t } = useTranslation();
  const { isLoading, repoStatus, commitAndPushChanges } = useVersionControlButtonsContext();
  const [commitMessage, setCommitMessage] = useState('');

  const share = async () => {
    await commitAndPushChanges(commitMessage);
    onClose();
  };

  if (isLoading || !repoStatus) {
    return <SyncLoadingIndicator heading={t('sync_header.controlling_service_status')} />;
  }

  if (!hasChangesToShare(repoStatus)) {
    return <GiteaFetchCompleted heading={t('sync_header.nothing_to_push')} />;
  }

  return (
    <div className={classes.form}>
      <StudioParagraph>{t('sync_header.describe_and_validate_sub_message')}</StudioParagraph>
      <FileChangesInfoModal fileChanges={repoStatus.contentStatus} />
      <StudioTextarea
        label={t('sync_header.describe_changes_made')}
        value={commitMessage}
        onChange={(event) => setCommitMessage(event.target.value)}
        rows={4}
      />
      <StudioButton
        className={classes.shareButton}
        onClick={share}
        disabled={isPreparing}
        loading={isPreparing}
      >
        {t('sync_header.describe_and_validate_btnText')}
      </StudioButton>
    </div>
  );
}
