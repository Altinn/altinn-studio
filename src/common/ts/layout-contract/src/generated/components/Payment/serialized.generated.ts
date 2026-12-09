import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBSummarizable } from '../../common.generated';

export type CompPaymentSerialized = {
  type: 'Payment';
  renderAsSummary?: boolean;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBSummarizable;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 67fc86b3b4cf80a16ac9b7cbe673658808d7a6ff8eaef2d3ae66d165b861b115
