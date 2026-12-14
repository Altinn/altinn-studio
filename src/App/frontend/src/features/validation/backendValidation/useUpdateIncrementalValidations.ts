import { useCallback } from 'react';

import deepEqual from 'fast-deep-equal';

import { FormStore } from 'src/features/form/FormContext';
import {
  mapBackendIssuesToComponentValidations,
  mapBackendIssuesToFieldValidations,
  mapBackendIssuesToTaskValidations,
  mapBackendValidationsToValidatorGroups,
  mapValidatorGroupsToDataModelValidations,
} from 'src/features/validation/backendValidation/backendValidationUtils';
import type { FormStoreState } from 'src/features/form/FormContext';
import type { BackendValidationIssue, BackendValidationIssueGroups, BaseValidation } from 'src/features/validation';

/**
 * Hook for updating incremental validations from various sources (usually the validations updated from last saved data)
 */
export function useUpdateIncrementalValidations() {
  const updateBackendValidations = FormStore.validation.useUpdateBackendValidations();
  const formStore = FormStore.raw.useStore();

  return useCallback(
    (lastSaveValidations: BackendValidationIssueGroups) => {
      updateIncrementalValidations(
        lastSaveValidations,
        formStore.getState().validation.backendIssues,
        updateBackendValidations,
        formStore.getState().validation.state.task,
      );
    },
    [formStore, updateBackendValidations],
  );
}

export function updateIncrementalValidations(
  lastSaveValidations: BackendValidationIssueGroups,
  previousBackendIssues: BackendValidationIssue[],
  updateBackendValidations: FormStoreState['validation']['updateBackendValidations'],
  // Task errors are kept from state, not derived from the issues, because the bootstrap builds them from the task-level
  // issues only
  previousTaskValidations: BaseValidation[],
  // Returns the same issue when it did not move, and undefined when its row was deleted
  moveWithItsRows: (issue: BackendValidationIssue) => BackendValidationIssue | undefined = (issue) => issue,
) {
  const movedIssues = previousBackendIssues.flatMap((issue) => moveWithItsRows(issue) ?? []);

  // Validators that did not run on save are not in lastSaveValidations, and keep their issues
  const backendIssues = [
    ...movedIssues.filter((issue) => !(issue.source in lastSaveValidations)),
    ...Object.values(lastSaveValidations).flat(),
  ];

  const previousValidatorGroups = mapBackendValidationsToValidatorGroups(previousBackendIssues);

  // Task validations are replaced per validator, like the field validations
  const newTaskValidations = [
    ...previousTaskValidations.filter((validation) => !(validation.source in lastSaveValidations)),
    ...mapBackendIssuesToTaskValidations(Object.values(lastSaveValidations).flat()),
  ];
  const taskValidations = deepEqual(previousTaskValidations, newTaskValidations) ? undefined : newTaskValidations;

  // Mapping creates new validation ids, so only a clone keeps them equal for the comparison below
  const moved =
    movedIssues.length !== previousBackendIssues.length ||
    movedIssues.some((issue, i) => issue !== previousBackendIssues[i]);
  const newValidatorGroups = moved
    ? mapBackendValidationsToValidatorGroups(movedIssues)
    : structuredClone(previousValidatorGroups);
  for (const [group, validationIssues] of Object.entries(lastSaveValidations)) {
    newValidatorGroups[group] = mapBackendIssuesToFieldValidations(validationIssues);
  }

  // Validations linked to a component without a field are not part of the validator groups
  const componentValidations = mapBackendIssuesToComponentValidations(backendIssues);

  if (deepEqual(previousValidatorGroups, newValidatorGroups)) {
    // Don't update any field validations, only set last saved validations
    updateBackendValidations(
      undefined,
      { incremental: lastSaveValidations },
      taskValidations,
      componentValidations,
      backendIssues,
    );
    return;
  }

  const backendValidations = mapValidatorGroupsToDataModelValidations(newValidatorGroups);
  updateBackendValidations(
    backendValidations,
    { incremental: lastSaveValidations },
    taskValidations,
    componentValidations,
    backendIssues,
  );
}
