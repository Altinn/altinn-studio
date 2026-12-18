import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface AudioSrc {
  nb?: string;
  nn?: string;
  en?: string;
  [key: string]: string | undefined;
}

export type AudioSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Audio' } & ISummaryOverridesCommon);

export interface CompAudioExternal extends ComponentBase {
  type: 'Audio';
  textResourceBindings?: { altText?: ExprValToActualOrExpr<ExprVal.String> };
  audio?: IAudio;
  dataModelBindings?: undefined;
}

export interface IAudio {
  src: AudioSrc;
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
    renderInCardsMedia: true,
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
  layout: CompAudioExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: AudioSummaryOverridesWithRef;
};

// Source hash: 3aa22a80f4c2ad4b0ca82cf0964ea04e1184f93116fb5c6bd8dfcb676249e0d0
