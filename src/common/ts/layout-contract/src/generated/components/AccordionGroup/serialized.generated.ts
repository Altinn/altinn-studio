import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBSummarizable } from '../../common.generated';

export type CompAccordionGroupSerialized = {
  type: 'AccordionGroup';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> } & TRBSummarizable;
  children: string[];
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 2756265697f704d0a2f6f75f9972625f50831a0cf9100f5acadda47a356bb0e3
