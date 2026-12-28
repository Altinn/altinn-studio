import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBLabel, TRBSummarizable } from '../../common.generated';

export type CompTextSerialized = {
  type: 'Text';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  value: ExprValToActualOrExpr<ExprVal.String>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: cfd337cdd8fbf04760a94787aa11146f6ac59960ed3789f9e4aa25cce1d44dc6
