import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IFormatting, TRBLabel, TRBSummarizable } from '../../common.generated';

export type CompNumberSerialized = {
  type: 'Number';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  formatting?: IFormatting;
  value: ExprValToActualOrExpr<ExprVal.Number>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: a3926d932061704dfbcb180db8e4194b2b2f5095fa1070b6bf768108c853efb2
