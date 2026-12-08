import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type ActionButtonStyle = 'primary' | 'secondary';

export type CompActionButtonSerialized = {
  type: 'ActionButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  action: 'instantiate' | 'confirm' | 'sign' | 'reject';
  buttonStyle: ActionButtonStyle;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 1b125504000f7a8fcba4ea7ad709c8f641526b8f5487fb4fb38683f9d0e85710
