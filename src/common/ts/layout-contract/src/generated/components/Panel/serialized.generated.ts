import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type PanelVariant = 'info' | 'warning' | 'error' | 'success';

export type CompPanelSerialized = {
  type: 'Panel';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    body?: ExprValToActualOrExpr<ExprVal.String>;
  };
  variant?: PanelVariant;
  showIcon?: boolean;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: aa94ef17c965ef1b87fd0e98d6959f86e01c83ec787df811913578fa676dfb0b
