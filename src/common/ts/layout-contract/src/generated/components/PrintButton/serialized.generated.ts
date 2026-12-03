import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type CompPrintButtonSerialized = {
  type: 'PrintButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 3ca019d8de744de60c66448cfdbb8cb06db43ab9b8ab9ff5cdfa35fa48eecb89
