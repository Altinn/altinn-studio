import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon, TRBSummarizable } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompTabsExternal extends ComponentBase {
  type: 'Tabs';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable;
  size?: 'small' | 'medium' | 'large';
  defaultTab?: string;
  tabs: TabConfig[];
  dataModelBindings?: undefined;
}

export interface TabConfig {
  id: string;
  title: string;
  icon?: string;
  children: string[];
}

export type TabsSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Tabs' } & ISummaryOverridesCommon);

export const componentConfig = {
  category: CompCategory.Container,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInTabs: false,
    renderInCards: false,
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
  layout: CompTabsExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: TabsSummaryOverridesWithRef;
};

// Source hash: 39e08dc52b74822ddd8e9084a0c2cfdf444303de68598191fe4d02055347264a
