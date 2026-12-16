import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  FormComponentProps,
  IRawDataModelBinding,
  LabeledComponentProps,
  SaveWhileTyping,
  TRBFormComp,
  TRBSummarizable,
} from '../../common.generated';

export interface IDataModelBindingsForAddress {
  address: IRawDataModelBinding;
  zipCode: IRawDataModelBinding;
  postPlace: IRawDataModelBinding;
  careOf?: IRawDataModelBinding;
  houseNumber?: IRawDataModelBinding;
}

export type CompAddressSerialized = {
  type: 'Address';
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    careOfTitle?: ExprValToActualOrExpr<ExprVal.String>;
    zipCodeTitle?: ExprValToActualOrExpr<ExprVal.String>;
    postPlaceTitle?: ExprValToActualOrExpr<ExprVal.String>;
    houseNumberTitle?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBFormComp &
    TRBSummarizable;
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsForAddress;
  saveWhileTyping?: SaveWhileTyping;
  simplified?: boolean;
} & ComponentBase &
  FormComponentProps &
  LabeledComponentProps;

// Source hash: d15d234f1a63bf0e1ddc50b2d5832bbc27497a0c30a8d1b12f4cb26870e64624
