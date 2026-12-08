import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompPanelExternal extends ComponentBase {
  type: 'Panel';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    body?: ExprValToActualOrExpr<ExprVal.String>;
  };
  variant?: PanelVariant;
  showIcon?: boolean;
  dataModelBindings?: undefined;
}

export type PanelSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Panel' } & ISummaryOverridesCommon);

export type PanelVariant = 'info' | 'warning' | 'error' | 'success';

export const componentConfig = {
  category: CompCategory.Presentation,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInCards: false,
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
  layout: CompPanelExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: PanelSummaryOverridesWithRef;
};

// Source hash: 4c8f3033844741cb39ca3e3e55cdb8c67232dc1f0be714f88fda21bcc92e6926
