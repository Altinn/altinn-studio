import { useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioLabelAsParagraph,
  StudioParagraph,
  StudioSpinner,
} from '@designer/components';
import { PencilIcon } from '@designer/icons';
import type { BuildAppStatus } from 'app-shared/types/AppStatus';
import { appStatusTextKeys } from '../utils';
import { AppStatusDialog } from './AppStatusDialog';
import classes from './AppStatus.module.css';

export type AppStatusFieldProps = {
  status: BuildAppStatus | undefined;
  isLoading: boolean;
};

export function AppStatusField({ status, isLoading }: AppStatusFieldProps): ReactElement {
  const { t } = useTranslation();
  const [isDialogOpen, setIsDialogOpen] = useState(false);

  if (isLoading) {
    return (
      <div className={classes.field}>
        <StudioLabelAsParagraph>{t('app_create_release.app_status_legend')}</StudioLabelAsParagraph>
        <StudioSpinner aria-hidden data-size='sm' spinnerTitle={t('app_create_release.loading')} />
      </div>
    );
  }

  return (
    <div className={classes.field}>
      <StudioLabelAsParagraph>{t('app_create_release.app_status_legend')}</StudioLabelAsParagraph>
      <div className={classes.value}>
        <StudioParagraph>
          {status ? t(appStatusTextKeys[status]) : t('app_create_release.app_status_not_set')}
        </StudioParagraph>
        <StudioButton
          variant='secondary'
          data-size='sm'
          icon={<PencilIcon />}
          onClick={() => setIsDialogOpen(true)}
        >
          {status
            ? t('app_create_release.app_status_change')
            : t('app_create_release.app_status_set')}
        </StudioButton>
      </div>
      {!status && (
        <StudioParagraph data-size='sm'>
          {t('app_create_release.app_status_required')}
        </StudioParagraph>
      )}
      <AppStatusDialog
        open={isDialogOpen}
        onClose={() => setIsDialogOpen(false)}
        currentStatus={status}
      />
    </div>
  );
}
