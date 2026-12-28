import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  ISummaryOverridesCommon,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompDateExternal extends ComponentBase {
  type: 'Date';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  format?: string;
  value: ExprValToActualOrExpr<ExprVal.String>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
}

export type DateSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Date' } & ISummaryOverridesCommon);

export const componentConfig = {
  category: CompCategory.Presentation,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInTabs: true,
    renderInCards: true,
    renderInCardsMedia: false,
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
  layout: CompDateExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: DateSummaryOverridesWithRef;
};

// Source hash: 6216bb6bba30aa5c1552298ff3b54a21711a353d96d2bf7afdaac5846b03da1f
