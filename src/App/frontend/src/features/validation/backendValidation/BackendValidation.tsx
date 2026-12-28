import { useEffect } from 'react';

import deepEqual from 'fast-deep-equal';

import { useBackendValidationQuery } from 'src/core/queries/backendValidation';
import { FormStore } from 'src/features/form/FormContext';
import { replaceBackendIssues } from 'src/features/validation/backendValidation/backendValidationUtils';

export function BackendValidation() {
  const store = FormStore.raw.useStore();
  const updateBackendValidations = FormStore.validation.useUpdateBackendValidations();
  const { validations: queriedInitialValidations } = useBackendValidationQuery(true, { enabled: false });

  // This ensures manual refetches, such as when entering or leaving a subform, are reflected in state.
  useEffect(() => {
    const { backendIssues, processedLast } = store.getState().validation;
    // process/next applies its issues before it caches them, and saves may have updated them since
    if (!queriedInitialValidations || deepEqual(queriedInitialValidations, processedLast.initial)) {
      return;
    }
    // The query does not run the validators that skip saves, so their issues from the last submit stay
    const keptIssues = backendIssues.filter((issue) => issue.noIncrementalUpdates);
    replaceBackendIssues({
      issues: [...queriedInitialValidations.filter((issue) => !issue.noIncrementalUpdates), ...keptIssues],
      response: queriedInitialValidations,
      updateBackendValidations,
    });
  }, [queriedInitialValidations, store, updateBackendValidations]);

  return null;
}
