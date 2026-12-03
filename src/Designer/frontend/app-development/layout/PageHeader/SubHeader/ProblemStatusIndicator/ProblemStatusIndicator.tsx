import type { ReactElement } from 'react';
import { StudioButton, StudioDialog } from '@designer/components';
import {
  CheckmarkCircleFillIcon,
  ExclamationmarkTriangleIcon,
  SectionHeaderWarningIcon,
} from '@designer/icons';
import { AppValidationDialog } from 'app-shared/components/AppValidationDialog/AppValidationDialog';
import { appHasCriticalValidationErrors } from 'app-shared/utils/appValidationUtils';
import { type AppValidationResult } from 'app-development/hooks/queries/useAppValidationQuery';
import { useTranslation } from 'react-i18next';

import classes from '../SubHeader.module.css';

export type ProblemStatusIndicatorProps = {
  validationResult: AppValidationResult | undefined;
  validationUpdatedAt: number;
  isValidating: boolean;
  validationFailed: boolean;
  onRevalidate: () => void;
};

export const ProblemStatusIndicator = ({
  validationResult,
  validationUpdatedAt,
  isValidating,
  validationFailed,
  onRevalidate,
}: ProblemStatusIndicatorProps): ReactElement | null => {
  const { t } = useTranslation();

  // A failure replaces an earlier result, which may no longer be true after the change that made validation fail.
  // Replacing it is safe: the query does not fetch again when a reader mounts after a failure.
  if (validationFailed) {
    return (
      <StudioButton
        variant='tertiary'
        data-color='danger'
        icon={<SectionHeaderWarningIcon data-testid='validation-failed-icon' />}
        title={t('app_validation.failed')}
        loading={isValidating}
        onClick={onRevalidate}
      >
        {t('app_validation.failed_retry')}
      </StudioButton>
    );
  }
  // With a result, the indicator stays mounted while it revalidates and only shows that it is loading, so an open
  // dialog stays open.
  if (!validationResult) {
    return isValidating ? (
      <StudioButton variant='tertiary' loading data-testid='loading-spinner' />
    ) : null;
  }
  if (validationResult.isValid) {
    return (
      <StudioButton
        variant='tertiary'
        icon={<CheckmarkCircleFillIcon data-testid='checkmark-icon' />}
        loading={isValidating}
        onClick={onRevalidate}
      />
    );
  }

  const errorKeys = Object.keys(validationResult.errors ?? {});
  const { icon, color } = severityDisplay[getSeverity(errorKeys)];
  return (
    <StudioDialog.TriggerContext>
      <StudioDialog.Trigger
        variant='tertiary'
        icon={icon}
        data-color={color}
        className={classes.validationButton}
        loading={isValidating}
      >
        {errorKeys.length}
      </StudioDialog.Trigger>
      <AppValidationDialog
        validationResult={validationResult}
        validationUpdatedAt={validationUpdatedAt}
      />
    </StudioDialog.TriggerContext>
  );
};

type Severity = 'error' | 'warning';

const getSeverity = (errorKeys: string[]): Severity =>
  appHasCriticalValidationErrors(errorKeys) ? 'error' : 'warning';

const severityDisplay: Record<Severity, { icon: ReactElement; color: 'danger' | 'warning' }> = {
  error: { icon: <SectionHeaderWarningIcon data-testid='error-icon' />, color: 'danger' },
  warning: { icon: <ExclamationmarkTriangleIcon data-testid='warning-icon' />, color: 'warning' },
};
