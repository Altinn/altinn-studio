import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IButtonProps } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompLinkExternal extends ComponentBase, IButtonProps {
  type: 'Link';
  textResourceBindings?: {
    target?: ExprValToActualOrExpr<ExprVal.String>;
    title?: ExprValToActualOrExpr<ExprVal.String>;
    download?: ExprValToActualOrExpr<ExprVal.String>;
  };
  style: LinkStyle;
  openInNewTab?: boolean;
  dataModelBindings?: undefined;
}

export type LinkStyle = 'primary' | 'secondary' | 'link';

export const componentConfig = {
  category: CompCategory.Action,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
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
  layout: CompLinkExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: a06dd5a73fa48bcff83f7d01b2d6a9a259cf169ca9ba38ca0c90790b87929e84
