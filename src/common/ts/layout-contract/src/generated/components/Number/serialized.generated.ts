import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IFormatting, TRBLabel, TRBSummarizable } from '../../common.generated';

export type CompNumberSerialized = {
  type: 'Number';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: { notANumber?: ExprValToActualOrExpr<ExprVal.String> } & TRBSummarizable &
    TRBLabel;
  formatting?: IFormatting;
  value: ExprValToActualOrExpr<ExprVal.Number>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: de75f5beda4546ab8acd3fe6fec52281732cbfb674e956a045f626fbbbd5e340
