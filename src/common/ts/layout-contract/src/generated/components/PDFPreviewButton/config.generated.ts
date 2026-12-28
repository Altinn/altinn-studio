import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';
import { CompCategory } from '../../../types';

export type ActionButtonStyle = 'primary' | 'secondary';

export interface CompPDFPreviewButtonExternal extends ComponentBase {
  type: 'PDFPreviewButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  buttonStyle: ActionButtonStyle;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Action,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: true,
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
  layout: CompPDFPreviewButtonExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 75c82d039b23f2dfa22cf37cadfbab384dfd7a65884d8922873150881b7ef66a
