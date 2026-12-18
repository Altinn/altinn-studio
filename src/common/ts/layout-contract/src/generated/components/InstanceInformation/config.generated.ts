import {
  ComponentBase,
  ISummaryOverridesCommon,
  LabeledComponentProps,
  TRBLabel,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompInstanceInformationExternal extends ComponentBase, LabeledComponentProps {
  type: 'InstanceInformation';
  elements?: {
    dateSent?: boolean;
    sender?: boolean;
    receiver?: boolean;
    referenceNumber?: boolean;
  };
  textResourceBindings?: TRBLabel;
  dataModelBindings?: undefined;
}

export type InstanceInformationSummaryOverridesWithRef =
  | ({ componentId: string } & ISummaryOverridesCommon)
  | ({ componentType: 'InstanceInformation' } & ISummaryOverridesCommon);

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
  layout: CompInstanceInformationExternal;
  summaryOverrides: ISummaryOverridesCommon;
  summaryOverridesWithRef: InstanceInformationSummaryOverridesWithRef;
};

// Source hash: d7387ba5e46359698910571ce5150315bc2cfc9542f000725b476a589070e7ce
