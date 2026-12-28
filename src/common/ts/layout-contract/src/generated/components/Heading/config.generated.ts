import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompHeadingExternal extends ComponentBase {
  type: 'Heading';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  size: 'L' | 'M' | 'S' | 'h2' | 'h3' | 'h4';
  dataModelBindings?: undefined;
}

export type HeadingSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Heading' } & ISummaryOverridesCommon);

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
  layout: CompHeadingExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: HeadingSummaryOverridesWithRef;
};

// Source hash: baca536fb32f2b2251e6bdbf8a1b3fe16efd53ad40d75ec017bc0e04c0feaeac
