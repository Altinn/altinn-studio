import { useEffect, useId, useRef, useState, type ReactElement } from 'react';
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
      <StudioDialog.Block>{open && <ShareChangesForm onClose={onClose} />}</StudioDialog.Block>
    </StudioDialog>
  );
}

type ShareChangesFormProps = Pick<ShareChangesDialogProps, 'onClose'>;

function ShareChangesForm({ onClose }: ShareChangesFormProps): ReactElement {
  const { t } = useTranslation();
  const { commitAndPushChanges, onBeforeShare } = useVersionControlButtonsContext();
  const { owner, repoName } = useGiteaHeaderContext();
  const { data: repoStatus, refetch: refetchRepoStatus } = useRepoStatusQuery(owner, repoName);
  const preparation = useRef<Promise<RepoStatus | undefined>>(undefined);
  const [isPrepared, setIsPrepared] = useState(false);
  const [isSharing, setIsSharing] = useState(false);
  const [commitMessage, setCommitMessage] = useState('');

  // The preparation runs each time the dialog opens, since it can change the files to share. Meanwhile, the dialog lists
  // the changes in the status the header has, so the user can describe them.
  useEffect(() => {
    const prepare = async (): Promise<RepoStatus | undefined> => {
      try {
        await onBeforeShare?.();
      } catch (error) {
        // Sharing must still be possible when the preparation fails.
        console.error(error);
      }
      const { data } = await refetchRepoStatus();
      setIsPrepared(true);
      return data;
    };
    preparation.current = prepare();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const share = async () => {
    setIsSharing(true);
    const preparedStatus = await preparation.current;
    if (preparedStatus && !hasChangesToShare(preparedStatus)) {
      setIsSharing(false);
      return;
    }
    await commitAndPushChanges(commitMessage);
    onClose();
  };

  // The status the header has may not include the latest changes yet, so only the prepared status can say that there is
  // nothing to share.
  if (isSharing || !repoStatus || (!isPrepared && !hasChangesToShare(repoStatus))) {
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
      <StudioButton className={classes.shareButton} onClick={share}>
        {t('sync_header.describe_and_validate_btnText')}
      </StudioButton>
    </div>
  );
}
