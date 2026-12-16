import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, PageValidation } from '../../common.generated';

export type CompNavigationButtonsSerialized = {
  type: 'NavigationButtons';
  textResourceBindings?: {
    back?: ExprValToActualOrExpr<ExprVal.String>;
    next?: ExprValToActualOrExpr<ExprVal.String>;
    backToPage?: ExprValToActualOrExpr<ExprVal.String>;
  };
  showBackButton?: boolean;
  validateOnNext?: PageValidation;
  validateOnBackToSummary?: PageValidation;
  validateOnPrevious?: PageValidation;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: d43dbc7cc797f91d50482830461461fbeb93aff554ec74db9f4a96fb62cb4ce8
