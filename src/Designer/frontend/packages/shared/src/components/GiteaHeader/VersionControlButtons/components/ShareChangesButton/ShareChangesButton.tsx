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

export const ShareChangesButton = (): ReactElement => {
  const { hasPushRights, hasMergeConflict, repoStatus } = useVersionControlButtonsContext();

  const { t } = useTranslation();
  const shouldDisplayText = !useMediaQuery(MEDIA_QUERY_MAX_WIDTH);

  const [dialogOpen, setDialogOpen] = useState(false);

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
        onClick={() => setDialogOpen(true)}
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
      <ShareChangesDialog open={dialogOpen} onClose={() => setDialogOpen(false)} />
    </>
  );
};
