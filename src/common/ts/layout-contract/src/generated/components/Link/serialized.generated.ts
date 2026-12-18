import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IButtonProps } from '../../common.generated';

export type LinkStyle = 'primary' | 'secondary' | 'link';

export type CompLinkSerialized = {
  type: 'Link';
  textResourceBindings?: {
    target?: ExprValToActualOrExpr<ExprVal.String>;
    title?: ExprValToActualOrExpr<ExprVal.String>;
    download?: ExprValToActualOrExpr<ExprVal.String>;
  };
  style: LinkStyle;
  openInNewTab?: boolean;
  dataModelBindings?: undefined;
} & ComponentBase &
  IButtonProps;

// Source hash: fd5a3cb03bb048a0440af6a1ae5846393f387e4eb46a929bc40c89988c3ec4cb
