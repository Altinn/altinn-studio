import { CompCategory } from '@app/layout-contract';
import dot from 'dot-object';

import { evalExpr } from 'src/features/expressions';
import { ExprVal } from 'src/features/expressions/types';
import { getRepeatingBinding, isRepeatingComponent } from 'src/features/form/layout/utils/repeating';
import { MissingRowIdException } from 'src/features/formData/MissingRowIdException';
import { ALTINN_ROW_ID } from 'src/features/formData/types';
import { getRuntimeRowIndexes, withCurrentDataModelPath } from 'src/features/validation/deriveNodes';
import { ValidationMask } from 'src/features/validation/index';
import { selectValidations } from 'src/features/validation/utils';
import { getComponentDef } from 'src/layout';
import { getDerivedNodeDescendantIds } from 'src/utils/layout/derivedNodeTraversal';
import {
  getCurrentDataModelPath,
  getIndexedDataModelReference,
  getRowDataModelReference,
} from 'src/utils/layout/rowContext';
import type { FormStoreState } from 'src/features/form/FormContext';
import type { LayoutLookups } from 'src/features/form/layout/makeLayoutLookups';
import type { DerivedValidationNode } from 'src/features/validation/deriveNodes';
import type {
  DerivedValidationState,
  DerivedValidationStateInputs,
} from 'src/features/validation/deriveValidationState';
import type {
  FieldValidation,
  NodeRefValidation,
  NodeVisibility,
  ValidationSeverity,
} from 'src/features/validation/index';
import type { CompExternal } from 'src/layout/layout';
import type { RowContext } from 'src/utils/layout/rowContext';

export type RepeatingRowValidations = {
  context: RowContext;
  hidden: boolean;
  /** The `ValidationMask` bits of the component and this row that decide which messages are visible. */
  visibility: number;
  validations: FieldValidation[];
};

export function deriveRepeatingRowValidations(
  state: FormStoreState,
  node: DerivedValidationNode,
  item: CompExternal,
  inputs: DerivedValidationStateInputs,
  visibility: number,
): RepeatingRowValidations[] {
  if (!isRepeatingComponent(item) || !node.isValid || item.renderAsSummary) {
    return [];
  }
  const binding = getRepeatingBinding(item.type, item.dataModelBindings);
  if (!binding) {
    return [];
  }
  const groupBinding = getIndexedDataModelReference(binding, node.rowContexts);
  const model = state.data.models[groupBinding.dataType];
  const rows: unknown = dot.pick(groupBinding.field, model?.debouncedCurrentData);
  if (!model || !Array.isArray(rows)) {
    return [];
  }

  const runtimeRows = getRuntimeRowIndexes(state, inputs, node);
  const scope = inputs.descendantScope;
  const scopedRowIndex = scope?.nodeId === node.id ? scope.restriction : undefined;
  const indexes = scopedRowIndex === undefined ? rows.keys() : [scopedRowIndex];
  return Array.from(indexes).flatMap((rowIndex) => {
    if (rowIndex < 0 || rowIndex >= rows.length || (runtimeRows && !runtimeRows.has(rowIndex))) {
      return [];
    }
    const row: unknown = rows[rowIndex];
    const { field } = getRowDataModelReference({ groupBinding, rowIndex });
    const validations = [
      ...(model.validations.backend[field] ?? []).filter(
        (validation) => !validation.componentId || validation.componentId === node.id,
      ),
      ...(model.validations.invalidData[field] ?? []),
      ...(model.validations.schema[field] ?? []),
    ];
    if (validations.length === 0) {
      return [];
    }
    const rowId = typeof row === 'object' && row !== null && ALTINN_ROW_ID in row ? row[ALTINN_ROW_ID] : undefined;
    if (typeof rowId !== 'string' || rowId.length === 0) {
      throw new MissingRowIdException(field);
    }
    const context: RowContext = { groupBinding, rowIndex, rowId };
    const hidden =
      node.hidden ||
      ('hiddenRow' in item &&
        item.hiddenRow !== undefined &&
        evalExpr(
          item.hiddenRow,
          withCurrentDataModelPath(inputs.hiddenDataSources, getCurrentDataModelPath([...node.rowContexts, context])),
          {
            returnType: ExprVal.Boolean,
            defaultValue: false,
            errorIntroText: `Hidden row expression for ${node.id} failed`,
          },
        ));
    return [{ context, hidden, visibility: visibility | (state.validation.rowMasks[rowId] ?? 0), validations }];
  });
}

function getRowMask(row: RepeatingRowValidations, mask: NodeVisibility): number {
  if (typeof mask === 'number') {
    return mask;
  }
  return row.visibility | (mask === 'showAll' ? ValidationMask.Backend | ValidationMask.CustomBackend : 0);
}

interface RowValidationQuery {
  mask: NodeVisibility;
  severity?: ValidationSeverity;
  /** Includes rows hidden by `hiddenRow`. */
  includeHidden?: boolean;
  /** Limits the result to one row. */
  rowIndex?: number;
}

export function getRepeatingRowValidations(
  derived: DerivedValidationState,
  nodeId: string,
  { mask, severity, includeHidden = false, rowIndex }: RowValidationQuery,
): NodeRefValidation[] {
  const node = derived.nodeById.get(nodeId);
  if (!node) {
    return [];
  }
  return (derived.repeatingRowsByNode.get(nodeId) ?? []).flatMap((row) => {
    if ((!includeHidden && row.hidden) || (rowIndex !== undefined && row.context.rowIndex !== rowIndex)) {
      return [];
    }
    return selectValidations(row.validations, getRowMask(row, mask), severity).map((validation) => ({
      ...validation,
      baseComponentId: node.baseId,
      nodeId,
      rowContext: row.context,
    }));
  });
}

/**
 * Returns the row index when the validation belongs to one of this component's row objects, such as `Pets[2]`.
 * Such a validation carries the component's own node id, so only its row context names the row.
 */
export function getRowObjectIndex(validation: NodeRefValidation, nodeId: string): number | undefined {
  return validation.nodeId === nodeId ? validation.rowContext?.rowIndex : undefined;
}

export function hasRepeatingRowErrors(derived: DerivedValidationState, rowId: string, mask: NodeVisibility) {
  for (const rows of derived.repeatingRowsByNode.values()) {
    const row = rows.find(({ context }) => context.rowId === rowId);
    if (row && !row.hidden && selectValidations(row.validations, getRowMask(row, mask), 'error').length > 0) {
      return true;
    }
  }
  return false;
}

/**
 * A row-object message belongs to the repeating component, so navigating to it needs a form field in that row.
 * Returns the first visible one, or undefined when the row has none.
 */
export function getRepeatingRowFocusTarget(
  derived: DerivedValidationState,
  layoutLookups: LayoutLookups,
  nodeId: string,
  row: RowContext,
): string | undefined {
  return getDerivedNodeDescendantIds(derived.nodes, nodeId, row.rowIndex).find((id) => {
    const node = derived.nodeById.get(id);
    if (!node || node.hidden || !node.isValid || !node.rowIds.includes(row.rowId)) {
      return false;
    }
    const item = layoutLookups.getComponent(node.baseId);
    return (
      !('renderAsSummary' in item && item.renderAsSummary) && getComponentDef(item.type).category === CompCategory.Form
    );
  });
}
