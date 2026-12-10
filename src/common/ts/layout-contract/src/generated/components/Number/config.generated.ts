import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  IFormatting,
  ISummaryOverridesCommon,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompNumberExternal extends ComponentBase {
  type: 'Number';
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: { notANumber?: ExprValToActualOrExpr<ExprVal.String> } & TRBSummarizable &
    TRBLabel;
  formatting?: IFormatting;
  value: ExprValToActualOrExpr<ExprVal.Number>;
  direction?: 'horizontal' | 'vertical';
  icon?: string;
  dataModelBindings?: undefined;
}

export type NumberSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Number' } & ISummaryOverridesCommon);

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
  layout: CompNumberExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: NumberSummaryOverridesWithRef;
};

// Source hash: ba90f8c7636f4b1a006c7c1d621ff0898757220ec389fed2471dee0cf9625558
