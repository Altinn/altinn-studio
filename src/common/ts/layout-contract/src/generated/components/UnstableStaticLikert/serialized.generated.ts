import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  FormComponentProps,
  IRawDataModelBinding,
  IRawOption,
  TRBFormComp,
} from '../../common.generated';

export interface IDataModelBindingsUnstableStaticLikert {
  group: IRawDataModelBinding;
}

export interface IUnstableStaticLikertQuestion {
  key: string;
  title: string;
}

export type CompUnstableStaticLikertSerialized = {
  type: 'UnstableStaticLikert';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBFormComp;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsUnstableStaticLikert;
  category: string;
  options: IRawOption[];
  columns?: { value: string; divider: 'before' | 'after' | 'both' }[];
  questions: IUnstableStaticLikertQuestion[];
} & ComponentBase &
  FormComponentProps;

// Source hash: 51ec27a8b5bc4823d4fc90e39636ee2dd3f9a9fc84097c590a9450b434887457
