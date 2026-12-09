import { AnySummaryOverride, ComponentBase } from '../../common.generated';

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

export type CompSummary2Serialized = {
  type: 'Summary2';
  target?: SummaryTargetPage | SummaryTargetLayoutSet | SummaryTargetComponent;
  showPageInAccordion?: boolean;
  isCompact?: boolean;
  hideEmptyFields?: boolean;
  overrides?: (AnySummaryOverride | SummaryOverrideForPage)[];
  dataModelBindings?: undefined;
  textResourceBindings?: undefined;
} & ComponentBase;

// Source hash: 8b557f22fcde5fa848f78cb58f7c93e830bce5a94ababae835bff19a780e1203
