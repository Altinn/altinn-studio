import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompParagraphExternal extends ComponentBase {
  type: 'Paragraph';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  dataModelBindings?: undefined;
}

export type ParagraphSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Paragraph' } & ISummaryOverridesCommon);

export const componentConfig = {
  category: CompCategory.Presentation,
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
    isSummarizable: true,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompParagraphExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: ParagraphSummaryOverridesWithRef;
};

// Source hash: 746705bb56100adcb04a53541b42b2dfae074242c1ff351c54cc307e097a35a4
