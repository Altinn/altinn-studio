import type { ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { failureErrorType } from 'admin/features/apps/utils/failureGroups';

import classes from './WorkflowFailureGroups.module.css';

export type FailureErrorKindProps = {
  errorType?: string | null;
  httpStatusCode?: number | null;
};

/**
 * The error type and the HTTP status of a failed step's last error. The error type is the app's
 * own text, shown as it came.
 */
export const FailureErrorKind = ({
  errorType,
  httpStatusCode,
}: FailureErrorKindProps): ReactElement => {
  const { t } = useTranslation();
  const type = failureErrorType(errorType);
  const httpStatus =
    httpStatusCode == null
      ? undefined
      : t('admin.workflows.error.http_status', { status: httpStatusCode });
  return (
    <span className={classes.errorKind}>
      {type && <code className={classes.engineText}>{type}</code>}
      {type && httpStatus && ' · '}
      {httpStatus}
      {!type && !httpStatus && t('admin.workflows.failure_groups.no_error_type')}
    </span>
  );
};
