import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  ISelectionComponent,
  ISummaryOverridesCommon,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompOptionExternal extends ComponentBase, ISelectionComponent {
  type: 'Option';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable & TRBLabel;
  value: ExprValToActualOrExpr<ExprVal.String>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
}

export type OptionSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Option' } & ISummaryOverridesCommon);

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
    canHaveOptions: true,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompOptionExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: OptionSummaryOverridesWithRef;
};

// Source hash: 73960b75312b521c32665bcafe969b4356c3a606d68ce6554d834239e6941c1e
