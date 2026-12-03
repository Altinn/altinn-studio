import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IQueryParameters } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompInstantiationButtonExternal extends ComponentBase {
  type: 'InstantiationButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  queryParameters?: IQueryParameters;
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
  layout: CompInstantiationButtonExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 78bdcd68a84e14e7af9251d52d861f358560bcb1775813bdea876ffa3e100cc8
