import {
  ComponentBase,
  FormComponentProps,
  ISelectionComponentFull,
  LabeledComponentProps,
  TRBFormComp,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { IDataModelBindingsOptionsSimple } from '../../serialized-common.generated';

export type CompDropdownSerialized = {
  type: 'Dropdown';
  textResourceBindings?: TRBFormComp & TRBSummarizable & TRBLabel;
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  alertOnChange?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsOptionsSimple;
} & ComponentBase &
  FormComponentProps &
  ISelectionComponentFull &
  LabeledComponentProps;

// Source hash: dca1807e5e52597c0cbf8ad87e82d4cf846b87036b43b3a80217d02868594da0
