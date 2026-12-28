import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompIFrameExternal extends ComponentBase {
  type: 'IFrame';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  sandbox?: ISandboxProperties;
  dataModelBindings?: undefined;
}

export type IFrameSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'IFrame' } & ISummaryOverridesCommon);

export interface ISandboxProperties {
  allowPopups?: boolean;
  allowPopupsToEscapeSandbox?: boolean;
}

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
  layout: CompIFrameExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: IFrameSummaryOverridesWithRef;
};

// Source hash: 8721fa28bfb8e886985c2278e7ed235d24a1e8560b71d6b3ec61ee138c48703f
