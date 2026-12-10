import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  GridRows,
  ISummaryOverridesCommon,
  LabeledComponentProps,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompGridExternal extends ComponentBase, LabeledComponentProps {
  type: 'Grid';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  rows: GridRows;
  dataModelBindings?: undefined;
}

export interface GridSummaryOverrides extends ISummaryOverridesCommon {
  hideEmptyRows?: boolean;
}

export type GridSummaryOverridesWithRef =
  | ({ componentId: string } & GridSummaryOverrides)
  | ({ componentType: 'Grid' } & GridSummaryOverrides);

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
  layout: CompGridExternal;
  summaryOverrides: GridSummaryOverrides;
  summaryOverridesWithRef: GridSummaryOverridesWithRef;
};

// Source hash: 8a606b5575f0a3e382e9f5d03dc9b6574e631ca6f182be0b9d8e7c7427322da4
