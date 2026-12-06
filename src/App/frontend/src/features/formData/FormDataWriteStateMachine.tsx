import dot from 'dot-object';
import deepEqual from 'fast-deep-equal';
import { applyPatch } from 'fast-json-patch';
import { isDraft, original } from 'immer';
import { v4 as uuidv4 } from 'uuid';
import type { IDataModelReference } from '@app/layout-contract/generated/common.generated';
import type { Draft } from 'immer';

import { runCalculations } from 'src/features/formData/calculations';
import { convertData } from 'src/features/formData/convertData';
import { createPatch } from 'src/features/formData/jsonPatch/createPatch';
import { DEFAULT_DEBOUNCE_TIMEOUT } from 'src/features/formData/types';
import { getFeature } from 'src/features/toggles';
import {
  hasSavedValueChanged,
  mapBackendIssuesToFieldValidations,
  moveIssueWithItsRows,
} from 'src/features/validation/backendValidation/backendValidationUtils';
import { updateIncrementalValidations } from 'src/features/validation/backendValidation/useUpdateIncrementalValidations';
import { deriveInvalidDataValidations } from 'src/features/validation/invalidDataValidation/InvalidDataValidation';
import { deriveSchemaValidations } from 'src/features/validation/schemaValidation/SchemaValidation';
import { updateBackendValidations } from 'src/features/validation/validationContext';
import type { FormStoreSet, FormStoreState } from 'src/features/form/FormContext';
import type { FDLeafValue, FormDataSliceProps } from 'src/features/formData/FormDataWrite';
import type { Proxy } from 'src/features/formData/FormDataWriteProxies';
import type { DebounceReason, FDSaveFinished, UpdatedDataModel } from 'src/features/formData/types';
import type { BackendValidationIssueGroups, FieldValidations } from 'src/features/validation';
import type { IInstance } from 'src/types/shared';

export interface DataModelValidationState {
  backend: FieldValidations;
  schema: FieldValidations;
  invalidData: FieldValidations;
}

export interface DataModelState {
  // These values contain the current data model, with the values immediately available whenever the user is typing.
  // Use these values to render the form, and for other cases where you need the current data model immediately.
  currentData: object;

  // This is a partial object containing potential invalid data, In the currentData object, these values will be
  // missing/undefined. The point of these values is for the data model to _seem like_ it can store anything, even
  // though some values are simply not valid according to the JsonSchema we need to follow. This is useful for example
  // when the user is typing a number, as the current model is updated for every keystroke, but if the user
  // types '-5', the model will be invalid until the user types the '5' as well. This way we can show the user the
  // value they are typing, as they are typing it, while also keeping it away from the data model until it is valid
  // to store in it.
  invalidCurrentData: object;

  // These values contain the current data model, with the values debounced at 400ms. This means that if the user is
  // typing, the values will be updated 400ms after the user stopped typing. Use these values when you need to perform
  // expensive operations on the data model, such as validation, calculations, or sending a request to save the model.
  debouncedCurrentData: object;

  // This is a debounced variant of the invalidCurrentData model. This is useful for example when you want to show
  // validation errors to the user, but you don't want to show them immediately as the user is typing. Instead,
  // should wait until the user has stopped typing for a while, and then show the validation errors based off of
  // this model.
  invalidDebouncedCurrentData: object;

  // These values contain the last saved data model, with the values that were last saved to the server. We use this
  // to determine if there are any unsaved changes, and to diff the current data model against the last saved data
  // model when saving. You probably don't need to use these values directly unless you know what you're doing.
  lastSavedData: object;

  // This identifies the specific data element in storage. This is needed for identifying the correct model when receiving updates from the server.
  // For stateless apps, this will be null.
  dataElementId: string | null;

  // Validation state is owned by each data model, so data and validations stay in the same part of the store.
  validations: DataModelValidationState;
}

interface LockRequest {
  key: string;
  whenAcquired: (uuid: string) => void;
}

export type FormDataSliceState = {
  // Data model state
  models: { [dataType: string]: DataModelState };

  // Auto-saving is turned on by default, and will automatically save the data model to the server whenever the
  // debouncedCurrentData model changes. This can be turned off when, for example, you want to save the data model
  // only when the user navigates to another page.
  autoSaving: boolean;

  // The time in milliseconds to debounce the currentData model. This is used to determine how long to wait after the
  // user has stopped typing before updating that data into the debouncedCurrentData model. Usually this will follow
  // the default value, it can also be changed at any time by each component that uses the FormDataWriter.
  debounceTimeout: number;

  // This is used to track whether the user has requested a manual save. When auto-saving is turned off, this is
  // the way we track when to save the data model to the server. It can also be used to trigger a manual save
  // as a way to immediately save the data model to the server, for example before locking the data model.
  manualSaveRequested: boolean;

  // This is used to track which component is currently blocking the auto-saving feature. If this is set to a string
  // value, auto-saving will be disabled, even if the autoSaving flag is set to true. This is useful when you want
  // to temporarily disable auto-saving, for example when clicking a CustomButton and waiting for the server to
  // respond. The server might read the data model, change it, and return changes back to the client, which could
  // cause data loss if we were to auto-save the data model while the server is still processing the request.
  lockedBy: string | undefined;
  lockQueue: LockRequest[];
};

export interface FDChange {
  // Overrides the timeout before the change is applied to the debounced data model. If not set, the default
  // timeout is used. The debouncing may also happen sooner than you think, if the user continues typing in
  // a form field that has a lower timeout. This is because the debouncing is global, not per field.
  debounceTimeout?: number;
  callback?: (result: FDSetValueResult) => void;
}

export interface FDNewValue extends FDChange {
  reference: IDataModelReference;
  newValue: FDLeafValue;
}

export interface FDSetLeafValueInList extends FDChange {
  reference: IDataModelReference;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  findRow: (row: any) => boolean;
  field: string;
  newValue: FDLeafValue;
}

export interface FDNewValues extends FDChange {
  changes: FDNewValue[];
}

export interface FDAppendToListUnique {
  reference: IDataModelReference;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  newValue: any;
}

export interface FDAppendToList {
  reference: IDataModelReference;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  newValue: any;
}

export interface FDRemoveIndexFromList {
  reference: IDataModelReference;
  index: number;
}

export interface FDRemoveValueFromList {
  reference: IDataModelReference;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  value: any;
}

export interface FDRemoveFromListCallback {
  reference: IDataModelReference;
  startAtIndex?: number;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  callback: (value: any) => boolean;
}

export interface FDActionResult {
  instance?: IInstance;
  updatedDataModels:
    | {
        [dataElementId: string]: object;
      }
    | undefined;
  updatedValidationIssues: BackendValidationIssueGroups | undefined;
}

export interface FDSetValueSuccessful {
  newValue: FDLeafValue;
  convertedValue: FDLeafValue;
  error: boolean;
  hadError: boolean;
}

export const FDSetValueReadOnly = Symbol('FDSetValueReadOnly');
export const FDSetValueEqual = Symbol('FDSetValueEqual');
export const FDSetValueUnset = Symbol('FDSetValueUnset');

export type FDSetValueResult =
  FDSetValueSuccessful | typeof FDSetValueEqual | typeof FDSetValueReadOnly | typeof FDSetValueUnset;

export interface FormDataMethods {
  // Methods used for updating the data model. These methods will update the currentData model, and after
  // the debounce() method is called, the debouncedCurrentData model will be updated as well.
  setLeafValue: (change: FDNewValue) => void;
  setLeafValueInList: (change: FDSetLeafValueInList) => void;
  setMultiLeafValues: (changes: FDNewValues) => void;
  appendToListUnique: (change: FDAppendToListUnique) => void;
  appendToList: (change: FDAppendToList) => void;
  removeIndexFromList: (change: FDRemoveIndexFromList) => void;
  removeValueFromList: (change: FDRemoveValueFromList) => void;
  removeFromListCallback: (change: FDRemoveFromListCallback) => void;

  // Internal utility methods
  debounce: (reason: DebounceReason) => void;
  cancelSave: () => void;
  saveFinished: (props: FDSaveFinished) => void;
  requestManualSave: (setTo?: boolean) => void;
  lock: (request: LockRequest) => void;
  nextLock: () => void;
  unlock: (key: string, uuid: string, saveResult?: FDActionResult) => void;
}

function makeActions(
  set: FormStoreSet,
  { dataModels, changeInstance, getCalculationDataSources, locked }: FormDataSliceProps,
): FormDataMethods {
  const debounceOnBlur = getFeature('saveOnBlur').value;
  let calculationsInitialized = false;

  function isWritable(dataType: string) {
    return !locked && dataModels[dataType]?.writable === true;
  }

  function setDebounceTimeout(state: FormStoreState, change: FDChange) {
    state.data.debounceTimeout = change.debounceTimeout ?? DEFAULT_DEBOUNCE_TIMEOUT;
  }

  /**
   * Deduplicate the current data model and the debounced data model. This is used to prevent unnecessary
   * copies of the data model when the content inside them is the same. We do this when debouncing and saving,
   * as deepEqual is a fairly expensive operation, and the object references has to be the same for hasUnsavedChanges
   * to work properly.
   */
  function deduplicateModels(state: FormStoreState) {
    for (const [dataType, { currentData, debouncedCurrentData, lastSavedData }] of Object.entries(state.data.models)) {
      const models = [
        { key: 'currentData', model: currentData },
        { key: 'debouncedCurrentData', model: debouncedCurrentData },
        { key: 'lastSavedData', model: lastSavedData },
      ];

      const currentIsDebounced = currentData === debouncedCurrentData;
      const currentIsSaved = currentData === lastSavedData;
      const debouncedIsSaved = debouncedCurrentData === lastSavedData;
      if (currentIsDebounced && currentIsSaved && debouncedIsSaved) {
        return;
      }

      for (const modelA of models) {
        for (const modelB of models) {
          if (modelA.model === modelB.model) {
            continue;
          }
          if (deepEqual(modelA.model, modelB.model)) {
            state.data.models[dataType][modelB.key] = modelA.model;
            modelB.model = modelA.model;
          }
        }
      }
    }
  }

  function updateSchemaValidations(state: FormStoreState, dataType: string) {
    const model = state.data.models[dataType];
    if (model) {
      model.validations.schema = deriveSchemaValidations({
        formData: model.debouncedCurrentData,
        schemaResult: dataModels[dataType].schemaResult,
        dataElementId: model.dataElementId ?? dataType,
      });
    }
  }

  function updateInvalidDataValidations(state: FormStoreState, dataType: string) {
    const model = state.data.models[dataType];
    if (model) {
      model.validations.invalidData = deriveInvalidDataValidations({
        invalidData: model.invalidDebouncedCurrentData,
        dataElementId: model.dataElementId ?? dataType,
      });
    }
  }

  // Reading through immer drafts is slow, and comparing saved data can read much of it
  function withoutDraft<T extends object | undefined>(value: T): T {
    return isDraft(value) ? (original(value as Draft<T>) as T) : value;
  }

  function processChanges(state: FormStoreState, toProcess: FDSaveFinished) {
    const { validationIssues, savedData, newDataModels, instance } = toProcess;
    let hasBackendChanges = false;
    state.data.manualSaveRequested = false;
    const lastSavedBefore: Record<string, object | undefined> = {};
    const lastSavedAfter: Record<string, object | undefined> = {};

    if (instance) {
      changeInstance((prev) => ({ ...prev, ...instance, process: prev?.process }));
    }

    for (const [dataType, { dataElementId }] of Object.entries(state.data.models)) {
      const next = dataElementId
        ? newDataModels.find((m) => m.dataElementId === dataElementId)?.data // Stateful apps
        : newDataModels.find((m) => m.dataType === dataType)?.data; // Stateless apps
      // Nothing changes lastSavedData earlier in this update, so the draft's original is the data before the save
      lastSavedBefore[dataElementId ?? dataType] = withoutDraft(state.data.models[dataType].lastSavedData);
      lastSavedAfter[dataElementId ?? dataType] = withoutDraft(next ?? savedData[dataType]);
      if (next) {
        const backendChangesPatch = createPatch({
          prev: savedData[dataType],
          next,
          current: state.data.models[dataType].currentData,
        });
        applyPatch(state.data.models[dataType].currentData, backendChangesPatch);
        state.data.models[dataType].lastSavedData = next;
        hasBackendChanges ||= backendChangesPatch.length > 0;
      } else {
        state.data.models[dataType].lastSavedData = savedData[dataType];
      }
    }

    if (validationIssues) {
      // Compares saved data, as the issues are about the data that was saved when they were found
      updateIncrementalValidations(
        validationIssues,
        state.validation.backendIssues,
        updateBackendValidations(state),
        state.validation.state.task,
        (issue) => {
          const before = issue.dataElementId ? lastSavedBefore[issue.dataElementId] : undefined;
          const after = issue.dataElementId ? lastSavedAfter[issue.dataElementId] : undefined;
          const moved = moveIssueWithItsRows(issue, before, after);
          // A validator that does not run on save can't tell whether its issue applies to the new value, so the issue
          // is hidden until the next submit runs the validator again
          const outdated = moved && issue.noIncrementalUpdates && hasSavedValueChanged(issue, moved, before, after);
          return outdated ? undefined : moved;
        },
      );
    }
    if (hasBackendChanges) {
      // When we've copied over changes into the current model from the backend, we should also debounce this
      // immediately. Some selectors, such as expressions, run on the debounced model
      // to avoid refetching on every keystroke, but will save effects to the current model (such
      // as which stale options to remove). So if the backend only saves this to the current model but not the
      // debounced model, we'd run into unwanted states.
      // Publish all backend changes together so calculations see the updated models.
      debounce(state, 'backendChanges');
    }
    deduplicateModels(state);
  }

  function debounce(state: FormStoreState, reason: DebounceReason) {
    if (reason === 'blur' && !debounceOnBlur) {
      return;
    }

    const hasChanges = Object.values(state.data.models).some(
      (model) => !deepEqual(model.currentData, model.debouncedCurrentData),
    );
    if (!calculationsInitialized || hasChanges) {
      runCalculations(state, getCalculationDataSources(), isWritable);
      calculationsInitialized = true;
    }

    for (const dataType of Object.keys(state.data.models)) {
      state.data.models[dataType].invalidDebouncedCurrentData = state.data.models[dataType].invalidCurrentData;
      updateInvalidDataValidations(state, dataType);
      if (deepEqual(state.data.models[dataType].debouncedCurrentData, state.data.models[dataType].currentData)) {
        state.data.models[dataType].debouncedCurrentData = state.data.models[dataType].currentData;
        continue;
      }

      state.data.models[dataType].debouncedCurrentData = state.data.models[dataType].currentData;
      updateSchemaValidations(state, dataType);
    }
  }

  function setValue(props: {
    reference: IDataModelReference;
    newValue: FDLeafValue;
    state: FormStoreState;
  }): FDSetValueSuccessful | typeof FDSetValueUnset {
    const { reference, newValue, state } = props;
    if (newValue === '' || newValue === null || newValue === undefined) {
      const prevValue = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
      const prevInvalidValue = dot.pick(reference.field, state.data.models[reference.dataType].invalidCurrentData);

      // We conflate null and undefined, so no need to set to null or undefined if the value is
      // already null or undefined
      if (prevValue !== null && prevValue !== undefined) {
        dot.delete(reference.field, state.data.models[reference.dataType].currentData);
      }
      if (prevInvalidValue !== null && prevInvalidValue !== undefined) {
        dot.delete(reference.field, state.data.models[reference.dataType].invalidCurrentData);
      }
      return FDSetValueUnset;
    } else {
      const hadError =
        dot.pick(reference.field, state.data.models[reference.dataType].invalidCurrentData) !== undefined;
      const schema = dataModels[reference.dataType].schemaResult.lookupTool.getSchemaForPath(reference.field)[0];
      const { newValue: convertedValue, error } = convertData(newValue, schema);
      if (error) {
        dot.delete(reference.field, state.data.models[reference.dataType].currentData);
        dot.str(reference.field, newValue, state.data.models[reference.dataType].invalidCurrentData);
      } else {
        dot.delete(reference.field, state.data.models[reference.dataType].invalidCurrentData);
        dot.delete(reference.field, state.data.models[reference.dataType].currentData);
        dot.str(reference.field, convertedValue, state.data.models[reference.dataType].currentData);
      }
      return { newValue, convertedValue, error, hadError };
    }
  }

  function setLeafValueInState(state: FormStoreState, { reference, newValue, callback, ...rest }: FDNewValue) {
    if (!isWritable(reference.dataType)) {
      window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
      callback?.(FDSetValueReadOnly);
      return;
    }
    const existingValue = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
    if (existingValue === newValue) {
      callback?.(FDSetValueEqual);
      return;
    }

    setDebounceTimeout(state, rest);
    const result = setValue({ newValue, reference, state });
    callback?.(result);
  }

  return {
    debounce: (reason: DebounceReason) =>
      set((state) => {
        debounce(state, reason);
      }),
    cancelSave: () =>
      set((state) => {
        state.data.manualSaveRequested = false;
        deduplicateModels(state);
      }),
    saveFinished: (props) =>
      set((state) => {
        processChanges(state, props);
      }),
    setLeafValue: (change) =>
      set((state) => {
        setLeafValueInState(state, change);
      }),
    setLeafValueInList: ({ reference, findRow, field, ...rest }) =>
      set((state) => {
        const list = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
        const index = Array.isArray(list) ? list.findIndex(findRow) : -1;
        if (index === -1) {
          return;
        }
        setLeafValueInState(state, {
          ...rest,
          reference: { ...reference, field: `${reference.field}[${index}].${field}` },
        });
      }),

    // All the list methods perform their work immediately, without debouncing, so that UI updates for new/removed
    // list items are immediate.
    appendToListUnique: ({ reference, newValue }) =>
      set((state) => {
        const dataState = state.data;
        if (!isWritable(reference.dataType)) {
          window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
          return;
        }
        const existingValue = dot.pick(reference.field, dataState.models[reference.dataType].currentData);
        if (Array.isArray(existingValue) && existingValue.includes(newValue)) {
          return;
        }

        if (Array.isArray(existingValue)) {
          existingValue.push(newValue);
        } else {
          dot.str(reference.field, [newValue], dataState.models[reference.dataType].currentData);
        }
      }),
    appendToList: ({ reference, newValue }) =>
      set((state) => {
        if (!isWritable(reference.dataType)) {
          window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
          return;
        }
        if (typeof newValue === 'object') {
          const model = state.data.models[reference.dataType].currentData;
          const existingValue = dot.pick(reference.field, model);
          const nextIndex = Array.isArray(existingValue) ? existingValue.length : 0;
          const flatObject = dot.dot(newValue);
          for (const path of Object.keys(flatObject)) {
            const fullPath = `${reference.field}[${nextIndex}].${path}`;
            const value = flatObject[path];
            setValue({ reference: { ...reference, field: fullPath }, newValue: value, state });
          }
          debounce(state, 'listChanges');
          return;
        }

        const model = state.data.models[reference.dataType].currentData;
        const existingValue = dot.pick(reference.field, model);
        if (Array.isArray(existingValue)) {
          existingValue.push(newValue);
        } else {
          dot.str(reference.field, [newValue], model);
        }
        debounce(state, 'listChanges');
      }),
    removeIndexFromList: ({ reference, index }) =>
      set((state) => {
        if (!isWritable(reference.dataType)) {
          window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
          return;
        }
        const existingValue = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
        if (index >= existingValue.length) {
          return;
        }

        existingValue.splice(index, 1);
        debounce(state, 'listChanges');
      }),

    removeValueFromList: ({ reference, value }) =>
      set((state) => {
        if (!isWritable(reference.dataType)) {
          window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
          return;
        }
        const existingValue = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
        if (!existingValue.includes(value)) {
          return;
        }

        existingValue.splice(existingValue.indexOf(value), 1);
        debounce(state, 'listChanges');
      }),
    removeFromListCallback: ({ reference, startAtIndex, callback }) =>
      set((state) => {
        if (!isWritable(reference.dataType)) {
          window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
          return;
        }
        // Debounce immediately after removal so the row disappears from expressions and the UI together.
        const model = state.data.models[reference.dataType].currentData;
        const existingValue = dot.pick(reference.field, model);
        if (!Array.isArray(existingValue)) {
          return;
        }
        if (
          startAtIndex !== undefined &&
          startAtIndex >= 0 &&
          startAtIndex < existingValue.length &&
          callback(existingValue[startAtIndex])
        ) {
          existingValue.splice(startAtIndex, 1);
        } else {
          let index = 0;
          while (index < existingValue.length) {
            if (callback(existingValue[index])) {
              existingValue.splice(index, 1);
            } else {
              index++;
            }
          }
        }
        debounce(state, 'listChanges');
      }),

    setMultiLeafValues: ({ changes, ...rest }) =>
      set((state) => {
        const changedTypes = new Set<string>();
        for (const { reference, newValue } of changes) {
          if (!isWritable(reference.dataType)) {
            window.logError(`Tried to write to readOnly dataType "${reference.dataType}"`);
            continue;
          }

          const existingValue = dot.pick(reference.field, state.data.models[reference.dataType].currentData);
          if (existingValue === newValue) {
            continue;
          }
          setValue({ newValue, reference, state });
          changedTypes.add(reference.dataType);
        }
        setDebounceTimeout(state, rest);
      }),
    requestManualSave: (setTo = true) =>
      set((state) => {
        state.data.manualSaveRequested = setTo;
      }),
    lock: (request) =>
      set((state) => {
        if (state.data.lockedBy) {
          state.data.lockQueue.push(request);
          return;
        }
        const uuid = uuidv4();
        state.data.lockedBy = `${request.key} (${uuid})`;
        request.whenAcquired(uuid);
      }),
    nextLock: () =>
      set((state) => {
        const next = state.data.lockQueue.shift();
        if (next) {
          const uuid = uuidv4();
          state.data.lockedBy = `${next.key} (${uuid})`;
          next.whenAcquired(uuid);
        }
      }),
    unlock: (key, uuid, actionResult) =>
      set((state) => {
        const expected = `${key} (${uuid})`;
        if (state.data.lockedBy !== expected) {
          throw new Error(
            `Tried to unlock with an invalid UUID (state is locked by ${state.data.lockedBy}, but ${expected} tried to unlock)`,
          );
        }

        // Update form data
        if (actionResult?.updatedDataModels) {
          const newDataModels: UpdatedDataModel[] = [];
          for (const dataElementId of Object.keys(actionResult.updatedDataModels)) {
            const dataType = Object.keys(state.data.models).find(
              (dt) => state.data.models[dt].dataElementId === dataElementId,
            );
            if (dataType) {
              const data = actionResult.updatedDataModels[dataElementId];
              newDataModels.push({ data, dataType, dataElementId });
            }
          }

          processChanges(state, {
            instance: actionResult.instance,
            newDataModels,
            savedData: Object.entries(state.data.models).reduce((savedData, [dataType, { lastSavedData }]) => {
              savedData[dataType] = lastSavedData;
              return savedData;
            }, {}),
            validationIssues: actionResult.updatedValidationIssues,
          });
        }

        /** Unlock. If there are more locks in the queue, the next one will be processed by
         * @see FormDataEffects
         */
        state.data.lockedBy = undefined;
      }),
  };
}

export function createFormDataWriteSlice(props: FormDataSliceProps, set: FormStoreSet): FormStoreState['data'] {
  const actions = makeActions(set, props);
  for (const name of Object.keys(actions)) {
    const fnName = name as keyof FormDataMethods;
    const original = actions[fnName];
    const proxyFn = props.proxies[fnName] as Proxy<keyof FormDataMethods>;
    const { proxy, method } = proxyFn(original);
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    actions[fnName] = (...args: any[]) => {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      proxy({ args: args as any, toCall: method });
    };
  }

  const models: FormDataSliceState['models'] = {};
  for (const [dataType, model] of Object.entries(props.dataModels)) {
    const emptyInvalidData = {};
    const backendValidations: FieldValidations = {};
    for (const validation of mapBackendIssuesToFieldValidations(model.initialValidationIssues ?? [])) {
      backendValidations[validation.field] ??= [];
      backendValidations[validation.field].push(validation);
    }

    models[dataType] = {
      currentData: model.initialData,
      invalidCurrentData: emptyInvalidData,
      debouncedCurrentData: model.initialData,
      invalidDebouncedCurrentData: emptyInvalidData,
      lastSavedData: model.initialData,
      dataElementId: model.dataElementId,
      validations: {
        backend: backendValidations,
        schema: deriveSchemaValidations({
          formData: model.initialData,
          schemaResult: model.schemaResult,
          dataElementId: model.dataElementId,
        }),
        invalidData: deriveInvalidDataValidations({
          invalidData: emptyInvalidData,
          dataElementId: model.dataElementId,
        }),
      },
    } satisfies DataModelState;
  }

  return {
    models,
    autoSaving: props.autoSaving,
    lockedBy: undefined,
    lockQueue: [],
    debounceTimeout: DEFAULT_DEBOUNCE_TIMEOUT,
    manualSaveRequested: false,
    ...actions,
  };
}
