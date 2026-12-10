import { ComponentBase, ISummaryOverridesCommon } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompDividerExternal extends ComponentBase {
  type: 'Divider';
  dataModelBindings?: undefined;
  textResourceBindings?: undefined;
}

export type DividerSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'Divider' } & ISummaryOverridesCommon);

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
  layout: CompDividerExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: DividerSummaryOverridesWithRef;
};

// Source hash: f5acc7b39b12b64ed139582ba8e9cdc2f0d748c4d2417392b5cd6ea186a59478
