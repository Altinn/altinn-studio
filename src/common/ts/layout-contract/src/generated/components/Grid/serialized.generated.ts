import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  GridRows,
  LabeledComponentProps,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';

export type CompGridSerialized = {
  type: 'Grid';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  rows: GridRows;
  dataModelBindings?: undefined;
} & ComponentBase &
  LabeledComponentProps;

// Source hash: 5e0f40e89c68bbc83d044317bcb3e5620c730c63dc45aaa3662a1595b073058f
