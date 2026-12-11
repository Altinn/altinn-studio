import { useEffect } from 'react';

import { useUpdateInitialValidations } from 'src/core/queries/backendValidation';
import { FormStore } from 'src/features/form/FormContext';
import { replaceBackendIssues } from 'src/features/validation/backendValidation/backendValidationUtils';
import { useOnFormSubmitValidation } from 'src/features/validation/callbacks/onFormSubmitValidation';
import { useOurEffectEvent } from 'src/hooks/useOurEffectEvent';
import type { BackendValidationIssue } from 'src/features/validation';

/**
 * Shows the issues of a process/next that loaded the form again, once the form store made from the new bootstrap is in
 * place. It runs once per store, so it relies on the reload creating a new store, which FormProvider carries them into.
 */
export function ProcessNextIssuesAfterReload() {
  const store = FormStore.raw.useStore();
  const showValidationIssues = useOurEffectEvent(useShowValidationIssues());

  useEffect(() => {
    const { issuesAfterReload, setIssuesAfterReload } = store.getState().validation;
    if (issuesAfterReload) {
      setIssuesAfterReload(undefined);
      void showValidationIssues(issuesAfterReload);
    }
  }, [store, showValidationIssues]);

  return null;
}

export function useShowValidationIssues() {
  const onFormSubmitValidation = useOnFormSubmitValidation();
  const updateInitialValidations = useUpdateInitialValidations();
  const updateBackendValidations = FormStore.validation.useUpdateBackendValidations();
  const setShowAllUnboundValidations = FormStore.validation.useSetShowAllUnboundValidations();

  return async (validationIssues: BackendValidationIssue[]) => {
    // Only process/next runs all validators, so its issues replace the ones from validators that skip saves. Updating
    // the cache is not enough for that, as BackendValidation keeps those issues when the cache changes.
    replaceBackendIssues({ issues: validationIssues, response: validationIssues, updateBackendValidations });
    updateInitialValidations(validationIssues);

    const hasValidationErrors = await onFormSubmitValidation(true);
    if (!hasValidationErrors) {
      await setShowAllUnboundValidations();
    }
  };
}
