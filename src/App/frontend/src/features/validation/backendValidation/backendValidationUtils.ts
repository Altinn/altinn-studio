import dot from 'dot-object';
import deepEqual from 'fast-deep-equal';
import { v4 as uuidv4 } from 'uuid';

import { ALTINN_ROW_ID } from 'src/features/formData/types';
import { BackendValidationSeverity, BuiltInValidationIssueSources, ValidationMask } from 'src/features/validation';
import type { FormStoreState } from 'src/features/form/FormContext';
import type { TextReference } from 'src/features/language/useLanguage';
import type {
  BackendComponentValidation,
  BackendFieldValidatorGroups,
  BackendValidationIssue,
  BaseValidation,
  DataModelValidations,
  FieldValidation,
  ValidationSeverity,
} from 'src/features/validation';

const emptyObject = {};
const emptyArray = [];

/**
 * We need to map the severity we get from backend into the format used when storing in redux.
 */
const severityMap: { [s in BackendValidationSeverity]: ValidationSeverity } = {
  [BackendValidationSeverity.Error]: 'error',
  [BackendValidationSeverity.Warning]: 'warning',
  [BackendValidationSeverity.Informational]: 'info',
  [BackendValidationSeverity.Success]: 'success',
};

export function getValidationIssueSeverity(issue: BackendValidationIssue): ValidationSeverity {
  return severityMap[issue.severity];
}

/**
 * Checks the source field of a validation issue to determine if it is a standard backend validation
 * which is already covered by frontend validation and should therefore not be shown as it would be a duplicate
 */
function isStandardBackend(rawSource: string): boolean {
  const source = rawSource.includes('+') ? rawSource.split('+')[0] : rawSource;
  return Object.values<string>(BuiltInValidationIssueSources).includes(source);
}

/**
 * Builds the indexed id (as used by nodes) of the component the issue is linked to, if any
 */
export function getIndexedComponentId(issue: BackendValidationIssue): string | undefined {
  const { componentId, rowIndexes } = issue;
  if (!componentId) {
    return undefined;
  }
  return rowIndexes?.length ? `${componentId}-${rowIndexes.join('-')}` : componentId;
}

/**
 * Identify category (visibility mask)
 * Standard validation sources should use the Backend mask
 * Custom backend validations should use the CustomBackend mask
 */
function getBackendValidationCategory(issue: BackendValidationIssue): number {
  if (isStandardBackend(issue.source) || issue.noIncrementalUpdates) {
    return ValidationMask.Backend;
  }
  if (issue.showImmediately) {
    return 0;
  }
  if (issue.actLikeRequired) {
    return ValidationMask.Required;
  }
  return ValidationMask.CustomBackend;
}

/**
 * Extracts field validations from a list of validation issues and assigns the correct data type based on the dataElementId
 * Will skip over any validations that are missing a field and/or dataElementId
 */
export function mapBackendIssuesToFieldValidations(issues: BackendValidationIssue[]): FieldValidation[] {
  const fieldValidations: FieldValidation[] = [];
  for (const issue of issues) {
    const { field, source, noIncrementalUpdates, dataElementId } = issue;

    if (!field) {
      continue;
    }

    if (!dataElementId) {
      continue;
    }

    const componentId = getIndexedComponentId(issue);
    fieldValidations.push({
      field,
      dataElementId,
      severity: getValidationIssueSeverity(issue),
      message: getValidationIssueMessage(issue),
      category: getBackendValidationCategory(issue),
      source,
      noIncrementalUpdates,
      backendValidationId: uuidv4(),
      ...(componentId ? { componentId } : {}),
    });
  }

  return fieldValidations;
}

/**
 * Extracts validations linked to a component, but not to a field validation (missing field and/or dataElementId)
 */
export function mapBackendIssuesToComponentValidations(
  issues: BackendValidationIssue[] | undefined,
): BackendComponentValidation[] {
  if (!issues) {
    return emptyArray;
  }
  const componentValidations: BackendComponentValidation[] = [];
  for (const issue of issues) {
    const { field, source, noIncrementalUpdates, dataElementId } = issue;
    const componentId = getIndexedComponentId(issue);
    if (!componentId || (field && dataElementId)) {
      continue;
    }

    componentValidations.push({
      componentId,
      ...(dataElementId ? { dataElementId } : {}),
      severity: getValidationIssueSeverity(issue),
      message: getValidationIssueMessage(issue),
      category: getBackendValidationCategory(issue),
      source,
      noIncrementalUpdates,
      backendValidationId: uuidv4(),
    });
  }
  return componentValidations.length ? componentValidations : emptyArray;
}

/**
 * Extracts validations for the task as a whole: issues linked to no component, and to no field in a data element
 * (missing field and/or dataElementId)
 */
export function mapBackendIssuesToTaskValidations(issues: BackendValidationIssue[] | undefined): BaseValidation[] {
  if (!issues) {
    return emptyArray;
  }
  const taskValidations: BaseValidation[] = [];
  for (const issue of issues) {
    const { field, source, noIncrementalUpdates, dataElementId } = issue;
    if (issue.componentId || (field && dataElementId)) {
      continue;
    }
    if (field) {
      window.logWarnOnce(
        `The validator '${source}' returned an issue with Field '${field}' but no DataElementId. An issue with Field ` +
          `must also have DataElementId, the id of the data element the field is in. Without it, the issue is ` +
          `shown in the error report instead of on the field.`,
      );
    }

    const severity = getValidationIssueSeverity(issue);
    const message = getValidationIssueMessage(issue);

    taskValidations.push({ severity, message, category: 0, source, noIncrementalUpdates });
  }
  return taskValidations;
}

export function mapBackendValidationsToValidatorGroups(
  validations: BackendValidationIssue[] | undefined,
): BackendFieldValidatorGroups {
  if (!validations) {
    return emptyObject;
  }
  // Note that we completely ignore task validations (validations not related to form data) on initial validations,
  // this is because validations like minimum number of attachments in application metadata is not really useful to show initially
  const fieldValidations = mapBackendIssuesToFieldValidations(validations);
  const validatorGroups: BackendFieldValidatorGroups = {};
  for (const validation of fieldValidations) {
    if (!validatorGroups[validation.source]) {
      validatorGroups[validation.source] = [];
    }
    validatorGroups[validation.source].push(validation);
  }
  return validatorGroups;
}

/**
 * Gets the message to show for a backend validation issue. The text key is translated here when the app or the
 * language package has it. Otherwise the description, which the backend translates, is shown as it is.
 */
export function getValidationIssueMessage(issue: BackendValidationIssue): TextReference {
  const { customTextKey, customTextParameters, description, code } = issue;
  const fallback = description || code || customTextKey;

  if (customTextKey) {
    return { key: customTextKey, customTextParameters, fallback };
  }

  return { key: undefined, fallback };
}

export function mapValidatorGroupsToDataModelValidations(
  validators: BackendFieldValidatorGroups,
): DataModelValidations {
  const backendValidations: DataModelValidations = {};

  // Map validator groups to validations per data type and field
  for (const group of Object.values(validators)) {
    for (const validation of group) {
      if (!backendValidations[validation.dataElementId]) {
        backendValidations[validation.dataElementId] = {};
      }

      if (!backendValidations[validation.dataElementId][validation.field]) {
        backendValidations[validation.dataElementId][validation.field] = [];
      }

      backendValidations[validation.dataElementId][validation.field].push(validation);
    }
  }

  return backendValidations;
}

/**
 * Replaces all backend validation state with a full set of issues
 */
export function replaceBackendIssues({
  issues,
  response,
  updateBackendValidations,
}: {
  issues: BackendValidationIssue[];
  // The issues can be put together from more than one response. This is the one waitForValidation compares with the
  // cached response.
  response: BackendValidationIssue[];
  updateBackendValidations: FormStoreState['validation']['updateBackendValidations'];
}) {
  updateBackendValidations(
    mapValidatorGroupsToDataModelValidations(mapBackendValidationsToValidatorGroups(issues)),
    { initial: response },
    mapBackendIssuesToTaskValidations(issues),
    mapBackendIssuesToComponentValidations(issues),
    issues,
  );
}

/**
 * Moves an issue's field to where its rows are after a save, found by row id. Returns undefined when a row was deleted.
 * Data that is not loaded, or has no row ids, has no rows a save can move, so the field stays.
 */
export function moveIssueWithItsRows(
  issue: BackendValidationIssue,
  before: object | undefined,
  after: object | undefined,
): BackendValidationIssue | undefined {
  if (!issue.field || !before || !after) {
    return issue;
  }

  let beforePath = '';
  let afterPath = '';
  let end = 0;
  const oldRowIndexes: number[] = [];
  const newRowIndexes: number[] = [];
  for (const match of issue.field.matchAll(/\[(\d+)]/g)) {
    const path = issue.field.slice(end, match.index);
    beforePath += path;
    afterPath += path;
    end = match.index + match[0].length;

    const index = Number(match[1]);
    const rowId = dot.pick(`${beforePath}[${index}].${ALTINN_ROW_ID}`, before);
    const rowsAfter = dot.pick(afterPath, after);
    const newIndex =
      rowId === undefined
        ? index
        : Array.isArray(rowsAfter)
          ? rowsAfter.findIndex((row) => row?.[ALTINN_ROW_ID] === rowId)
          : -1;
    if (newIndex === -1) {
      return undefined;
    }

    beforePath += `[${index}]`;
    afterPath += `[${newIndex}]`;
    oldRowIndexes.push(index);
    newRowIndexes.push(newIndex);
  }

  const field = afterPath + issue.field.slice(end);
  if (field === issue.field) {
    return issue;
  }
  return { ...issue, field, rowIndexes: moveRowIndexes(issue.rowIndexes, oldRowIndexes, newRowIndexes) };
}

/**
 * The row indexes of the issue's component follow its field only when they are the rows the field is in, so they stay
 * when they point to other rows.
 */
function moveRowIndexes(componentRowIndexes: number[] | undefined, oldRowIndexes: number[], newRowIndexes: number[]) {
  const sameRows =
    !!componentRowIndexes?.length &&
    componentRowIndexes.length <= oldRowIndexes.length &&
    componentRowIndexes.every((index, i) => index === oldRowIndexes[i]);
  return sameRows ? newRowIndexes.slice(0, componentRowIndexes.length) : componentRowIndexes;
}

/**
 * Whether a save changed the value at an issue's field. `moved` is the issue from moveIssueWithItsRows, so its field
 * points to the same rows after the save. Data that is not loaded counts as unchanged.
 */
export function hasSavedValueChanged(
  issue: BackendValidationIssue,
  moved: BackendValidationIssue,
  before: object | undefined,
  after: object | undefined,
): boolean {
  if (!issue.field || !moved.field || !before || !after) {
    return false;
  }
  return !deepEqual(dot.pick(issue.field, before), dot.pick(moved.field, after));
}
