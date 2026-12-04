import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type ActionButtonStyle = 'primary' | 'secondary';

export type CompPDFPreviewButtonSerialized = {
  type: 'PDFPreviewButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  buttonStyle: ActionButtonStyle;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 72576d061a3a775351e688cafff8052d89a2c1186a0204d2e9350745dbd4a0ee
