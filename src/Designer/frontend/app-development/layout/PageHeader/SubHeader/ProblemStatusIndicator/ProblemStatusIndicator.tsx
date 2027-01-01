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
  refetchValidation: () => void;
  validationPending: boolean;
};

export const ProblemStatusIndicator = ({
  validationResult,
  refetchValidation,
  validationPending,
}: ProblemStatusIndicatorProps) => {
  const { t } = useTranslation();
  const revalidate = () => {
    refetchValidation();
  };

  // The dialog reads the validation query too, and react-query fetches a query without data, or with stale data, when
  // a component reading it mounts. So the dialog must not be unmounted on each request or rendered without a result:
  // either makes a failing validation repeat endlessly.
  if (validationPending && !validationResult) {
    return <StudioButton variant='tertiary' loading data-testid='loading-spinner'></StudioButton>;
  }
  if (!validationResult) {
    return (
      <StudioButton
        variant='tertiary'
        data-color='danger'
        icon={<SectionHeaderWarningIcon data-testid='validation-failed-icon' />}
        title={t('app_validation.failed')}
        onClick={revalidate}
      ></StudioButton>
    );
  }
  if (validationResult?.isValid) {
    return (
      <StudioButton
        variant='tertiary'
        icon={<CheckmarkCircleFillIcon data-testid='checkmark-icon' />}
        loading={validationPending}
        onClick={revalidate}
      ></StudioButton>
    );
  }

  const getValidationStatus = (): ValidationSeverity => {
    const errorKeys = Object.keys(validationResult.errors || {});
    const hasCriticalErrors = appHasCriticalValidationErrors(errorKeys);
    return hasCriticalErrors ? ValidationSeverity.ERROR : ValidationSeverity.WARNING;
  };

  const getStatusIcon = (status: ValidationSeverity) => {
    switch (status) {
      case ValidationSeverity.INFO:
        return null;
      case ValidationSeverity.WARNING:
        return <ExclamationmarkTriangleIcon data-testid='warning-icon' />;
      case ValidationSeverity.ERROR:
        return <SectionHeaderWarningIcon data-testid='error-icon' />;
    }
  };

  const members = Object.entries(validationResult.errors || {});
  enum ValidationSeverity {
    INFO = 'INFO',
    WARNING = 'WARNING',
    ERROR = 'ERROR',
  }
  const validationSeverity = getValidationStatus();
  const icon = getStatusIcon(validationSeverity);

  const dataColor = validationSeverity === ValidationSeverity.WARNING ? 'warning' : 'danger';
  return (
    <StudioDialog.TriggerContext>
      <StudioDialog.Trigger
        variant='tertiary'
        icon={icon}
        data-color={dataColor}
        className={classes.validationButton}
        loading={validationPending}
      >
        {members.length}
      </StudioDialog.Trigger>
      <AppValidationDialog />
    </StudioDialog.TriggerContext>
  );
};
