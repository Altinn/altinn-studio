import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IButtonProps } from '../../common.generated';

export type CompButtonSerialized = {
  type: 'Button';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  dataModelBindings?: undefined;
} & ComponentBase &
  IButtonProps;

// Source hash: d911217e32d34db2d5c250180bfe0fcb44916f7980de6f9104c9d4d195bfe411
