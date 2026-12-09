import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompUnstableStaticLikertItemExternal extends ComponentBase {
  type: 'UnstableStaticLikertItem';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  key: string;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Presentation,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInCards: false,
    renderInCardsMedia: false,
    renderInTabs: false,
  },
  behaviors: {
    isSummarizable: false,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompUnstableStaticLikertItemExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: ba4404fc664ff17c63b66dc2b9d8b7810a46245812380668ba9131b0e42409bf
