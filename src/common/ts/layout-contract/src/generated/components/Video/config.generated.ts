import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompVideoExternal extends ComponentBase {
  type: 'Video';
  textResourceBindings?: { altText?: ExprValToActualOrExpr<ExprVal.String> };
  video?: IVideo;
  dataModelBindings?: undefined;
}

export interface IVideo {
  src: VideoSrc;
}

export interface VideoSrc {
  nb?: string;
  nn?: string;
  en?: string;
  [key: string]: string | undefined;
}

export type VideoSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Video' } & ISummaryOverridesCommon);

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
  layout: CompVideoExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: VideoSummaryOverridesWithRef;
};

// Source hash: 17d1c80a17dcff042c72702109db205ca4a2d47449c9afce099e4076777afdf7
