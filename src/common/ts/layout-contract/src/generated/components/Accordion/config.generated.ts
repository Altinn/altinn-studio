import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, HeadingLevel, TRBSummarizable } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompAccordionExternal extends ComponentBase {
  type: 'Accordion';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> } & TRBSummarizable;
  children: string[];
  openByDefault?: ExprValToActualOrExpr<ExprVal.Boolean>;
  headingLevel?: HeadingLevel;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Container,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: true,
    renderInCards: true,
    renderInCardsMedia: false,
    renderInTabs: true,
  },
  behaviors: {
    isSummarizable: true,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompAccordionExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 2fc9119679cc3457dff22f4f48438b54daa8e6df04a8d9d6b3d7f03928a19912
