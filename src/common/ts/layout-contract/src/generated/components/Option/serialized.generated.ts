import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  ISelectionComponent,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';

export type CompOptionSerialized = {
  type: 'Option';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  value: ExprValToActualOrExpr<ExprVal.String>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
} & ComponentBase &
  ISelectionComponent;

// Source hash: 78420485daefe9b98450cea9826f70b3f958a20fcfbbfa54686eff131d8be873
