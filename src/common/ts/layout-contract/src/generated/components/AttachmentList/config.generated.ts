import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export type AttachmentListSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'AttachmentList' } & ISummaryOverridesCommon);

export interface CompAttachmentListExternal extends ComponentBase {
  type: 'AttachmentList';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  dataTypeIds?: string[];
  links?: boolean;
  groupByDataTypeGrouping?: boolean;
  showDataTypeDescriptions?: boolean;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Presentation,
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
  layout: CompAttachmentListExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: AttachmentListSummaryOverridesWithRef;
};

// Source hash: ea8f0e9b0105e79afbc5af0478c32d69e63f4f23c51b6635b7af0c00355a2ab9
