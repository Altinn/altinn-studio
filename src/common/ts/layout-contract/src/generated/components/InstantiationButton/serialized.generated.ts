import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IQueryParameters } from '../../common.generated';

export type CompInstantiationButtonSerialized = {
  type: 'InstantiationButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  queryParameters?: IQueryParameters;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 9ae7e0555aca198aa1f69f7ef37192ba079113d54883d0f3d3ae15acb22404fe
