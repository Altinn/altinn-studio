import { useState, type ReactElement } from 'react';
import { useMediaQuery } from '@designer/hooks';
import { StudioBadge, StudioButton } from '@designer/components';
import { UploadIcon } from '@designer/icons';
import classes from './ShareChangesButton.module.css';
import { useTranslation } from 'react-i18next';
import { useVersionControlButtonsContext } from '../../context';
import { MEDIA_QUERY_MAX_WIDTH } from 'app-shared/constants';
import { hasChangesToShare } from '../../utils/repoStatus';
import { ShareChangesDialog } from '../ShareChangesDialog';
import { useGiteaHeaderContext } from '../../../context/GiteaHeaderContext';
import { useRepoStatusQuery } from 'app-shared/hooks/queries';

export const ShareChangesButton = (): ReactElement => {
  const { hasPushRights, hasMergeConflict, repoStatus, onBeforeShare } =
    useVersionControlButtonsContext();
  const { owner, repoName } = useGiteaHeaderContext();
  const { refetch: refetchRepoStatus } = useRepoStatusQuery(owner, repoName);

  const { t } = useTranslation();
  const shouldDisplayText = !useMediaQuery(MEDIA_QUERY_MAX_WIDTH);

  const [dialogOpen, setDialogOpen] = useState(false);
  const [isPreparing, setIsPreparing] = useState(false);

  // The preparation runs each time the dialog opens, since it can change the files to share. Meanwhile, the dialog
  // lists the changes in the status the header has.
  const openDialog = async () => {
    setDialogOpen(true);
    if (isPreparing) return;
    setIsPreparing(true);
    // Sharing must still be possible when the preparation fails.
    await onBeforeShare?.().catch(console.error);
    await refetchRepoStatus();
    setIsPreparing(false);
  };

  const displayNotification: boolean =
    !!repoStatus && hasChangesToShare(repoStatus) && !hasMergeConflict;

  const renderCorrectTitle = () => {
    if (!hasPushRights) {
      return t('sync_header.sharing_changes_no_access');
    }
    return t('sync_header.changes_to_share');
  };

  return (
    <>
      <StudioButton
        className={classes.pushButton}
        onClick={openDialog}
        disabled={!hasPushRights || hasMergeConflict}
        title={renderCorrectTitle()}
        icon={<UploadIcon />}
        variant='tertiary'
        aria-label={t('sync_header.changes_to_share')}
      >
        {shouldDisplayText && t('sync_header.changes_to_share')}
        {displayNotification && (
          <StudioBadge role='status' className={classes.badge} data-color='danger' />
        )}
      </StudioButton>
      <ShareChangesDialog
        open={dialogOpen}
        isPreparing={isPreparing}
        onClose={() => setDialogOpen(false)}
      />
    </>
  );
};
