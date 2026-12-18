import { ComponentBase, PageValidation } from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { CompCategory } from '../../../types';

export type ButtonColor = 'first' | 'second' | 'success' | 'danger';

export type ButtonStyle = 'primary' | 'secondary' | 'tertiary';

export type ClientAction =
  NextPageAction | PreviousPageAction | NavigateToPageAction | SubformAction;

export interface CloseSubformAction {
  id: 'closeSubform';
  type: 'ClientAction';
  validation?: PageValidation;
}

export interface CompCustomButtonExternal extends ComponentBase {
  type: 'CustomButton';
  actions: CustomAction[];
  buttonStyle?: ButtonStyle;
  buttonColor?: ButtonColor;
  buttonSize?: CustomButtonSize;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    tableTitle?: ExprValToActualOrExpr<ExprVal.String>;
  };
  dataModelBindings?: undefined;
}

export type CustomAction = ClientAction | ServerAction;

export type CustomButtonSize = 'sm' | 'md' | 'lg' | 'small' | 'medium' | 'large';

export interface NavigateToPageAction {
  id: 'navigateToPage';
  type: 'ClientAction';
  validation?: PageValidation;
  metadata: { page: string };
}

export interface NextPageAction {
  id: 'nextPage';
  type: 'ClientAction';
  validation?: PageValidation;
}

export interface PreviousPageAction {
  id: 'previousPage';
  type: 'ClientAction';
  validation?: PageValidation;
}

export interface ServerAction {
  id: string;
  type: 'ServerAction';
  validation?: PageValidation;
}

export type SubformAction = CloseSubformAction;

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
  layout: CompCustomButtonExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: 5b33dbbf974878e40772bba28f93a68d7e848bf2c8e4d3b61a6bfaca10b97e61
