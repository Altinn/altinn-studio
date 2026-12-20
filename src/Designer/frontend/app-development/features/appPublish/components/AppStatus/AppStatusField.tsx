import { useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { StudioAlert, StudioParagraph, StudioProperty } from '@designer/components';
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

  return (
    <div className={classes.field}>
      <StudioProperty.Button
        property={t('app_create_release.app_status_legend')}
        value={status && t(appStatusTextKeys[status])}
        disabled={isLoading}
        withoutNegativeMargin
        className={classes.statusProperty}
        onClick={() => setIsDialogOpen(true)}
      />
      {!isLoading && !status && (
        <StudioAlert data-color='warning' data-size='sm'>
          <StudioParagraph>{t('app_create_release.app_status_required')}</StudioParagraph>
        </StudioAlert>
      )}
      <AppStatusDialog
        open={isDialogOpen}
        onClose={() => setIsDialogOpen(false)}
        currentStatus={status}
      />
    </div>
  );
}
