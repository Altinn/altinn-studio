import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, IRawDataModelBinding, IRawOption } from '../../common.generated';

export interface IDataModelBindingsUnstableStaticLikert {
  group: IRawDataModelBinding;
}

export type CompUnstableStaticLikertSerialized = {
  type: 'UnstableStaticLikert';
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsUnstableStaticLikert;
  category: string;
  options: IRawOption[];
  columns?: { value: string; divider: 'before' | 'after' | 'both' }[];
  children: string[];
} & ComponentBase;

// Source hash: ec162a4029a44c54e64bf741427cc7fa5821d7595de4f32d5f07cd5d270474df
