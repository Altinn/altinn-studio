import { ExprVal, ExprValToActualOrExpr } from '@app/layout-contract';
import {
  ComponentBase,
  IRawDataModelBinding,
  IRawOption,
} from '@app/layout-contract/generated/common.generated';

export interface IDataModelBindingsUnstableLikert {
  group: IRawDataModelBinding;
}

export type CompUnstableLikertSerialized = {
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
} & ComponentBase;

// Source hash: 3f416da92af720f948b1f82ea316a8a87b0e4d93b62c172643b1b60f5b404879
