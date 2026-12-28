import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon, TRBSummarizable } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompGroupExternal extends ComponentBase {
  type: 'Group';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBSummarizable;
  groupingIndicator?: 'indented' | 'panel';
  children: string[];
  headingLevel?: 2 | 3 | 4 | 5 | 6;
  dataModelBindings?: undefined;
}

export type GroupSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Group' } & ISummaryOverridesCommon);

export const componentConfig = {
  category: CompCategory.Container,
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
    isSummarizable: true,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompGroupExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: GroupSummaryOverridesWithRef;
};

// Source hash: 1f1f5ea1959520876a869c1fba1834fa4699e8884f6ea41420633add7836b933
