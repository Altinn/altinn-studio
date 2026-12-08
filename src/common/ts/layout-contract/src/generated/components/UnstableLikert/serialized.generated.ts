import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  FormComponentProps,
  IRawDataModelBinding,
  IRawOption,
  TRBFormComp,
} from '../../common.generated';

export interface IDataModelBindingsUnstableLikert {
  group: IRawDataModelBinding;
}

export interface IUnstableLikertQuestion {
  key: string;
  title: string;
}

export type CompUnstableLikertSerialized = {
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
} & ComponentBase &
  FormComponentProps;

// Source hash: 1f184b5e9a0700d9f02f9d0aaf1e3d9a6839d540106358b000793540d0a0dea9
