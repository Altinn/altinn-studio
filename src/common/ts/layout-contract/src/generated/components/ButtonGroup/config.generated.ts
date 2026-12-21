import { ComponentBase, LabeledComponentProps, TRBLabel } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompButtonGroupExternal extends ComponentBase, LabeledComponentProps {
  type: 'ButtonGroup';
  children: string[];
  textResourceBindings?: TRBLabel;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Container,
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
    isSummarizable: false,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompButtonGroupExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: bdd2c7ba10a32dbec30c8dd3ab2bb2b2af1708009ad664ab3ae2556bc783bc3c
