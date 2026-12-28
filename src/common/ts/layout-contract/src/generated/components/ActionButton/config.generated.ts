import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';
import { CompCategory } from '../../../types';

export type ActionButtonStyle = 'primary' | 'secondary';

export interface CompActionButtonExternal extends ComponentBase {
  type: 'ActionButton';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  action: 'instantiate' | 'confirm' | 'sign' | 'reject';
  buttonStyle: ActionButtonStyle;
  dataModelBindings?: undefined;
}

export const componentConfig = {
  category: CompCategory.Action,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: true,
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
  layout: CompActionButtonExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: a8150a92b2a24e97ac685a21aa78a601d2bf209e511feac2a4242d5bfc6c9e3d
