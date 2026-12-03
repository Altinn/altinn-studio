import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type AlertSeverity = 'success' | 'warning' | 'danger' | 'info';

export type CompAlertSerialized = {
  type: 'Alert';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    body?: ExprValToActualOrExpr<ExprVal.String>;
  };
  severity: AlertSeverity;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 2779e88f26af5fce78e37e7ae0889a5aff87bbb4b408dc1945cd2f65bf72f4da
