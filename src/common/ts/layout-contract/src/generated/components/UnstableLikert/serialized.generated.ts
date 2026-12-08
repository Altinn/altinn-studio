import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IRawDataModelBinding, IRawOption } from '../../common.generated';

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

// Source hash: f7997dcc765476ce82bd5f6e01eb8ad6ec8b79ad5e7dc92d66301088eaee9b51
