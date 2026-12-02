import { ComponentBase, PageValidation } from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';

export type ButtonColor = 'first' | 'second' | 'success' | 'danger';

export type ButtonStyle = 'primary' | 'secondary' | 'tertiary';

export type ClientAction =
  NextPageAction | PreviousPageAction | NavigateToPageAction | SubformAction;

export interface CloseSubformAction {
  id: 'closeSubform';
  type: 'ClientAction';
  validation?: PageValidation;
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

export type CompCustomButtonSerialized = {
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
} & ComponentBase;

// Source hash: 833027e3e070679c17759f2ecf4fe8feddac7abc62bfd92d6f9209d4907d967c
