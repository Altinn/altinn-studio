import { useCallback, useRef } from 'react';

import { useTaskOverrides } from 'src/core/contexts/TaskOverrides';
import { useGetCachedInstanceData, useInstanceDataQuery } from 'src/core/queries/instance';
import { useExpressionDataSourcesBaseForStoreSelector } from 'src/features/expressions/runtime/useExpressionDataSources';
import { FormStore } from 'src/features/form/FormContext';
import {
  processLayoutSettings,
  usePdfExclusions,
  usePdfLayoutName,
  useRawPageOrder,
} from 'src/features/form/layoutSettings/processLayoutSettings';
import { getUiFolderSettings } from 'src/features/form/ui';
import { useProcessTaskId } from 'src/features/instance/useProcessTaskId';
import { FrontendValidationSource, ValidationMask } from 'src/features/validation';
import { createValidationStateDeriver } from 'src/features/validation/createValidationStateDeriver';
import {
  buildDerivedValidationState,
  emptyBreakdown,
  getDeepNodeRefValidations,
  getNodeRefValidations,
  getValidationsForNode,
} from 'src/features/validation/deriveValidationState';
import { hasRepeatingRowErrors } from 'src/features/validation/repeatingRowValidations';
import { useAllNavigationParams } from 'src/hooks/navigation';
import { useIsPdf } from 'src/hooks/useIsPdf';
import { useShallowMemo } from 'src/hooks/useShallowMemo';
import type { AnyValidation, NodeRefValidation, NodeVisibility, ValidationSeverity } from 'src/features/validation';
import type {
  DerivedValidationStateInputs,
  ValidationVisibilityBreakdown as ValidationVisibilityBreakdownType,
} from 'src/features/validation/deriveValidationState';

export type ValidationVisibilityBreakdown = ValidationVisibilityBreakdownType;

const emptyArray: never[] = [];

function useDerivedValidationStateInputs(): DerivedValidationStateInputs {
  const pageOrder = useRawPageOrder();
  const pdfLayoutName = usePdfLayoutName();
  const isPdf = useIsPdf();
  const pdfExclusions = usePdfExclusions();
  const hiddenDataSources = useExpressionDataSourcesBaseForStoreSelector({ errorSuffix: 'hidden expressions' });
  const evalDataSources = useExpressionDataSourcesBaseForStoreSelector({ errorSuffix: 'validation expressions' });
  const instanceData = useInstanceDataQuery({ select: (instance) => instance.data }).data ?? emptyArray;
  const taskId = useProcessTaskId();

  return {
    pageOrder,
    pdfLayoutName,
    pdfExcludedComponents: isPdf ? pdfExclusions.components : emptyArray,
    hiddenDataSources,
    evalDataSources,
    instanceData,
    taskId,
  };
}

function useValidationStateDeriver() {
  const navigationParams = useAllNavigationParams();
  const deriver = useRef<ReturnType<typeof createValidationStateDeriver>>(undefined);
  deriver.current ??= createValidationStateDeriver();
  const derive = deriver.current;

  return useCallback(
    (state: Parameters<typeof derive>[0], inputs: Parameters<typeof derive>[1]) =>
      derive(state, inputs, [navigationParams]),
    [derive, navigationParams],
  );
}

function useCompleteValidationSnapshot(enabled: boolean) {
  const state = FormStore.raw.useSelector((state) => (enabled ? state : undefined));
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return state ? derive(state, inputs) : undefined;
}

function usePageScopedValidationSnapshot(pageKeys: string[]) {
  const state = FormStore.raw.useSelector((state) => state);
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return derive(state, { ...inputs, includedPageKeys: pageKeys });
}

function usePageScopedNodeValidationSelection<T>(
  baseComponentId: string,
  indexedId: string | undefined,
  select: (derived: ReturnType<typeof buildDerivedValidationState>, indexedId: string | undefined) => T,
) {
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return FormStore.raw.useMemoSelector((state) => {
    const pageKey = state.bootstrap.layoutLookups.componentToPage[baseComponentId];
    const derived = derive(state, {
      ...inputs,
      includedPageKeys: pageKey ? [pageKey] : undefined,
      includedNodeIds: indexedId ? [indexedId] : emptyArray,
    });
    return select(derived, indexedId);
  });
}

/**
 * Returns a stable callback that derives from the store snapshot available when
 * it is called, without subscribing this hook to derived validation changes.
 */
function useFreshDerivedStateBuilder() {
  const store = FormStore.raw.useStore();
  const isPdf = useIsPdf();
  const getCachedInstanceData = useGetCachedInstanceData();
  const taskOverrides = useTaskOverrides();
  const { instanceOwnerPartyId, instanceGuid, taskId: urlTaskId } = useAllNavigationParams();
  const hiddenDataSources = useExpressionDataSourcesBaseForStoreSelector({ errorSuffix: 'hidden expressions' });
  const evalDataSources = useExpressionDataSourcesBaseForStoreSelector({ errorSuffix: 'validation expressions' });
  const snapshotInputs = useCallback((): DerivedValidationStateInputs => {
    const latestState = store.getState();
    const layoutSettings = processLayoutSettings(getUiFolderSettings(latestState.bootstrap.uiFolder));
    const instance = getCachedInstanceData(instanceOwnerPartyId, instanceGuid);

    return {
      pageOrder: layoutSettings.order,
      pdfLayoutName: layoutSettings.pdfLayoutName,
      pdfExcludedComponents: isPdf ? layoutSettings.pdfExclusions.components : emptyArray,
      hiddenDataSources,
      evalDataSources,
      instanceData: instance?.data ?? emptyArray,
      taskId: taskOverrides?.taskId ?? instance?.process?.currentTask?.elementId ?? urlTaskId,
    };
  }, [
    evalDataSources,
    getCachedInstanceData,
    hiddenDataSources,
    instanceGuid,
    instanceOwnerPartyId,
    isPdf,
    store,
    taskOverrides,
    urlTaskId,
  ]);

  return useCallback(() => buildDerivedValidationState(store.getState(), snapshotInputs()), [snapshotInputs, store]);
}

/** Selects validation visibility for one generated node from a page-scoped validation snapshot. */
export function useValidationVisibilityBreakdown(
  baseComponentId: string,
  indexedId: string | undefined,
): ValidationVisibilityBreakdownType {
  return usePageScopedNodeValidationSelection(baseComponentId, indexedId, (derived, indexedId) =>
    indexedId ? (derived.visibleBreakdownByNode.get(indexedId) ?? emptyBreakdown) : emptyBreakdown,
  );
}

/** Selects raw validations for one generated node from a page-scoped validation snapshot. */
export function useRawValidations(baseComponentId: string, indexedId: string | undefined): AnyValidation[] {
  return usePageScopedNodeValidationSelection(baseComponentId, indexedId, (derived, indexedId) =>
    indexedId ? (derived.rawValidationsByNode.get(indexedId) ?? emptyArray) : emptyArray,
  );
}

/** Selects visible validations for one generated node from a page-scoped validation snapshot. */
export function useVisibleValidations(
  baseComponentId: string,
  indexedId: string | undefined,
  showAll?: boolean,
): AnyValidation[] {
  return usePageScopedNodeValidationSelection(baseComponentId, indexedId, (derived, indexedId) =>
    indexedId ? getValidationsForNode(derived, indexedId, showAll ? 'showAll' : 'visible') : emptyArray,
  );
}

/** Returns visible descendant validations scoped to the page containing the requested base component. */
export function useVisibleValidationsDeep(
  baseComponentId: string,
  indexedId: string,
  mask: NodeVisibility,
  includeSelf: boolean,
  restriction?: number,
  severity?: ValidationSeverity,
): NodeRefValidation[] {
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return FormStore.raw.useMemoSelector((state) => {
    const pageKey = state.bootstrap.layoutLookups.componentToPage[baseComponentId];
    const derived = derive(state, {
      ...inputs,
      includedPageKeys: pageKey ? [pageKey] : undefined,
      descendantScope: { nodeId: indexedId, includeSelf: true, restriction },
    });
    return getDeepNodeRefValidations(derived, indexedId, { mask, severity, includeSelf, rowIndex: restriction });
  });
}

/**
 * Returns a callback for reading deep validations from the latest store state.
 * This is suitable for event handlers that run after the rendering snapshot.
 */
export function useVisibleValidationsDeepSelector() {
  const buildFreshDerivedState = useFreshDerivedStateBuilder();
  return useCallback(
    (
      indexedId: string,
      mask: NodeVisibility,
      includeSelf: boolean,
      restriction?: number,
      severity?: ValidationSeverity,
    ): NodeRefValidation[] => {
      const freshDerived = buildFreshDerivedState();
      return getDeepNodeRefValidations(freshDerived, indexedId, { mask, severity, includeSelf, rowIndex: restriction });
    },
    [buildFreshDerivedState],
  );
}

/** Returns validations across all generated nodes in the current form snapshot. */
export function useAllValidations(
  mask: NodeVisibility,
  severity?: ValidationSeverity,
  includeHidden = false,
): NodeRefValidation[] {
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return FormStore.raw.useMemoSelector((state) => {
    const derived = derive(state, inputs);
    return derived.nodes.flatMap((node) => getNodeRefValidations(derived, node.id, mask, severity, includeHidden));
  });
}

/** Returns validation arrays grouped by page from the current render snapshot. */
export function usePageValidations(pageKeys: string[]) {
  const derived = usePageScopedValidationSnapshot(pageKeys);
  return Object.fromEntries(
    pageKeys.map((pageKey) => {
      const nodeIds = derived.nodeIdsByPage.get(pageKey) ?? emptyArray;
      return [
        pageKey,
        {
          visibleErrors: nodeIds.flatMap((nodeId) => getNodeRefValidations(derived, nodeId, 'visible', 'error')),
          allErrors: nodeIds.flatMap((nodeId) => getNodeRefValidations(derived, nodeId, ValidationMask.All, 'error')),
        },
      ];
    }),
  );
}

/** Whether the page shows an error for an empty required field. */
export function usePageHasVisibleRequiredValidations(pageKey: string): boolean {
  const inputs = useDerivedValidationStateInputs();
  const derive = useValidationStateDeriver();
  return FormStore.raw.useMemoSelector((state) => {
    const derived = derive(state, { ...inputs, includedPageKeys: [pageKey] });
    return (derived.nodeIdsByPage.get(pageKey) ?? emptyArray).some((nodeId) =>
      getValidationsForNode(derived, nodeId, 'visible', 'error').some(
        (validation) => validation.source === FrontendValidationSource.EmptyField,
      ),
    );
  });
}

/** Returns a callback that builds the latest validation snapshot when invoked. */
export function useGetDerivedValidationState() {
  return useFreshDerivedStateBuilder();
}

/** Returns a callback for reading validations across all generated nodes from the latest store state. */
export function useGetNodesWithErrors() {
  const buildFreshDerivedState = useFreshDerivedStateBuilder();
  return useCallback(
    (mask: NodeVisibility, severity?: ValidationSeverity, includeHidden = false) => {
      const freshDerived = buildFreshDerivedState();
      return freshDerived.nodes.flatMap((node) =>
        getNodeRefValidations(freshDerived, node.id, mask, severity, includeHidden),
      );
    },
    [buildFreshDerivedState],
  );
}

/**
 * Returns a callback that removes form, page, and row visibility masks after
 * the validations they revealed have been resolved.
 */
export function usePruneValidationMasks() {
  const [formMask, pageMasks, rowMasks] = FormStore.raw.useShallowSelector((state) => [
    state.validation.formMask,
    state.validation.pageMasks,
    state.validation.rowMasks,
  ]);
  const hasMasks = Boolean(formMask || Object.keys(pageMasks).length || Object.keys(rowMasks).length);
  const derived = useCompleteValidationSnapshot(hasMasks);
  const setFormMask = FormStore.validation.useSetFormValidationMask();
  const setPageMask = FormStore.validation.useSetPageValidationMask();
  const setRowMask = FormStore.validation.useSetRowValidationMask();

  const hasFormErrors =
    !formMask ||
    !derived ||
    derived.nodes.some((node) => getNodeRefValidations(derived, node.id, formMask, 'error').length > 0);
  const stalePages = useShallowMemo(
    derived
      ? Object.entries(pageMasks)
          .filter(
            ([pageKey, mask]) =>
              !(derived.nodeIdsByPage.get(pageKey) ?? emptyArray).some(
                (nodeId) => getNodeRefValidations(derived, nodeId, mask, 'error').length > 0,
              ),
          )
          .map(([pageKey]) => pageKey)
      : emptyArray,
  );
  const staleRows = useShallowMemo(
    derived
      ? Object.entries(rowMasks)
          .filter(
            ([rowId, mask]) =>
              !(derived.nodeIdsByRowId.get(rowId) ?? emptyArray).some(
                (nodeId) => getNodeRefValidations(derived, nodeId, mask, 'error').length > 0,
              ) && !hasRepeatingRowErrors(derived, rowId, mask),
          )
          .map(([rowId]) => rowId)
      : emptyArray,
  );

  return useCallback(() => {
    if (formMask && !hasFormErrors) {
      setFormMask(undefined);
    }
    stalePages.forEach((pageKey) => setPageMask(pageKey, undefined));
    staleRows.forEach((rowId) => setRowMask(rowId, undefined));
  }, [formMask, hasFormErrors, setFormMask, setPageMask, setRowMask, stalePages, staleRows]);
}
