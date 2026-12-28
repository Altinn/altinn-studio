import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IQueryParameters } from '../../common.generated';

export type CompPaymentDetailsSerialized = {
  type: 'PaymentDetails';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  refetchDependencies?: IQueryParameters;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 4f3ef71ecca734c6f76862bbbd912127365c27da533ccb10505a4317973a66f0
