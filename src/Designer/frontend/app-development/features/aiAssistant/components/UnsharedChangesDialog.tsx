import { useId, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { StudioButton, StudioDialog, StudioHeading, StudioParagraph } from '@designer/components';
import classes from './UnsharedChangesDialog.module.css';

export type UnsharedChangesDialogProps = {
  open: boolean;
  onShareFirst: () => void;
  onContinue: () => void;
  onClose: () => void;
};

export function UnsharedChangesDialog({
  open,
  onShareFirst,
  onContinue,
  onClose,
}: UnsharedChangesDialogProps): ReactElement {
  const { t } = useTranslation();
  const headingId = useId();

  return (
    <StudioDialog
      open={open}
      onClose={onClose}
      closeButton={t('general.close')}
      aria-labelledby={headingId}
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('ai_assistant.uncommitted_changes_heading')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block className={classes.content}>
        <StudioParagraph>{t('ai_assistant.uncommitted_changes_description')}</StudioParagraph>
        <div className={classes.buttons}>
          <StudioButton onClick={onShareFirst}>
            {t('ai_assistant.uncommitted_changes_share')}
          </StudioButton>
          <StudioButton variant='secondary' onClick={onContinue}>
            {t('ai_assistant.uncommitted_changes_continue')}
          </StudioButton>
        </div>
      </StudioDialog.Block>
    </StudioDialog>
  );
}
