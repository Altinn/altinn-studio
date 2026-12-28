import { AnySummaryOverride, ComponentBase } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompSummary2External extends ComponentBase {
  type: 'Summary2';
  target?: SummaryTargetPage | SummaryTargetLayoutSet | SummaryTargetComponent;
  showPageInAccordion?: boolean;
  isCompact?: boolean;
  hideEmptyFields?: boolean;
  overrides?: (AnySummaryOverride | SummaryOverrideForPage)[];
  dataModelBindings?: undefined;
  textResourceBindings?: undefined;
}

export interface SummaryOverrideForPage {
  pageId: string;
  hidden?: boolean;
}

export interface SummaryTargetComponent {
  type?: 'component';
  id: string;
  taskId?: string;
}

export interface SummaryTargetLayoutSet {
  type: 'layoutSet';
  taskId?: string;
}

export interface SummaryTargetPage {
  type: 'page';
  id: string;
  taskId?: string;
}

export const componentConfig = {
  category: CompCategory.Presentation,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInCards: true,
    renderInCardsMedia: false,
    renderInTabs: true,
  },
  behaviors: {
    isSummarizable: false,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompSummary2External;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 96db368b5bfc6f2869f1cbbe6b69fba0841998865b18170f46e3d5fc6910583f
