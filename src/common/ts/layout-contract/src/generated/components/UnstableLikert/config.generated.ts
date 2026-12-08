import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  FormComponentProps,
  IDataModelReference,
  IRawOption,
  TRBFormComp,
} from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompUnstableLikertExternal extends ComponentBase, FormComponentProps {
  type: 'UnstableLikert';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBFormComp;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsUnstableLikert;
  category: string;
  options: IRawOption[];
  columns?: { value: string; divider: 'before' | 'after' | 'both' }[];
  questions: IUnstableLikertQuestion[];
}

export interface IDataModelBindingsUnstableLikert {
  group: IDataModelReference;
}

export interface IUnstableLikertQuestion {
  key: string;
  title: string;
}

export const componentConfig = {
  category: CompCategory.Form,
  availability: 'configurable',
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInCards: false,
    renderInCardsMedia: false,
    renderInTabs: false,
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
  layout: CompUnstableLikertExternal;
  summaryOverrides: undefined;
  summaryOverridesWithRef: undefined;
};

// Source hash: ec67dc4119b7db632d238291ce8da44b16300e53632cee4e181ebefdadb9e965
