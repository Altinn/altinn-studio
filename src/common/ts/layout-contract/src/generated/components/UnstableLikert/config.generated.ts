import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IDataModelReference, IRawOption } from '../../common.generated';
import { CompCategory } from '../../../types';

export interface CompUnstableLikertExternal extends ComponentBase {
  type: 'UnstableLikert';
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsUnstableLikert;
  category: string;
  options: IRawOption[];
  columns?: { value: string; divider: 'before' | 'after' | 'both' }[];
  children: string[];
}

export interface IDataModelBindingsUnstableLikert {
  group: IDataModelReference;
}

export const componentConfig = {
  category: CompCategory.Container,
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

// Source hash: 2f3c019f279078ec4eb08a76166e032db04636ae1d26261e5ac03aaf5fa80dcd
