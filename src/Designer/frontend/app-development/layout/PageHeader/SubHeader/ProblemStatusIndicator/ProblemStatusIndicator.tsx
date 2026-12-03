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

  // Without a result, the spinner and the failure button replace each other. With one, the indicator stays mounted
  // while it revalidates and only shows that it is loading, so an open dialog stays open.
  if (!validationResult) {
    if (isValidating) {
      return <StudioButton variant='tertiary' loading data-testid='loading-spinner' />;
    }
    if (!validationFailed) return null;
    return (
      <StudioButton
        variant='tertiary'
        data-color='danger'
        icon={<SectionHeaderWarningIcon data-testid='validation-failed-icon' />}
        title={t('app_validation.failed')}
        onClick={onRevalidate}
      />
    );
  }

  const revalidationFailedTitle = validationFailed
    ? t('app_validation.revalidation_failed')
    : undefined;

  if (validationResult.isValid) {
    return (
      <StudioButton
        variant='tertiary'
        icon={<CheckmarkCircleFillIcon data-testid='checkmark-icon' />}
        title={revalidationFailedTitle}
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
        title={revalidationFailedTitle}
        loading={isValidating}
      >
        {errorKeys.length}
      </StudioDialog.Trigger>
      <AppValidationDialog
        validationResult={validationResult}
        validationUpdatedAt={validationUpdatedAt}
        validationFailed={validationFailed}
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
