import { ComponentBase, PageValidation } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompNavigationBarExternal extends ComponentBase {
  type: 'NavigationBar';
  compact?: boolean;
  validateOnForward?: PageValidation;
  validateOnBackward?: PageValidation;
  dataModelBindings?: undefined;
  textResourceBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Action,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInCards: false,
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
  layout: CompNavigationBarExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: f872b167071df4538bf7c70662d407c9425ce554dc98961017622768cfe6ec17
