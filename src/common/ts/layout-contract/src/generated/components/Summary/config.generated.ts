import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompSummaryExternal extends ComponentBase {
  type: 'Summary';
  componentRef: string;
  largeGroup?: boolean;
  excludedChildren?: string[];
  textResourceBindings?: { returnToSummaryButtonTitle?: ExprValToActualOrExpr<ExprVal.String> };
  display?: SummaryDisplayProperties;
  dataModelBindings?: undefined;
}

export interface SummaryDisplayProperties {
  hideChangeButton?: boolean;
  hideValidationMessages?: boolean;
  useComponentGrid?: boolean;
  hideBottomBorder?: boolean;
  nextButton?: boolean;
}

export const componentConfig = {
  category: CompCategory.Presentation,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInCards: true,
    renderInCardsMedia: false,
    renderInTabs: true,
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
  layout: CompSummaryExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 4c7ba7b1003b88bf075e53f6b7feaa0261b871f2d2da891d50605dba997e69c3
