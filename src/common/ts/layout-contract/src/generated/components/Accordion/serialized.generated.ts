import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, HeadingLevel, TRBSummarizable } from '../../common.generated';

export type CompAccordionSerialized = {
  type: 'Accordion';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> } & TRBSummarizable;
  children: string[];
  openByDefault?: ExprValToActualOrExpr<ExprVal.Boolean>;
  headingLevel?: HeadingLevel;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 955cf48e86734940febda10a970125797ab1d8f1659e71c267625658811155b9
