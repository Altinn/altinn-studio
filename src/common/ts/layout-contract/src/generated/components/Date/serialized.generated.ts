import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBLabel, TRBSummarizable } from '../../common.generated';

export type CompDateSerialized = {
  type: 'Date';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  format?: string;
  value: ExprValToActualOrExpr<ExprVal.String>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 93761ef16e29ac23af5df0ffaa6da7a0ee083a8528f4d323a31b0988faa3c078
