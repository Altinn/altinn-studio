import {
  ComponentBase,
  FormComponentProps,
  IRawDataModelBinding,
  TRBFormComp,
} from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';

export type CompAddToListSerialized = {
  type: 'AddToList';
  textResourceBindings?: TRBFormComp;
  title: string;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: { data: IRawDataModelBinding };
} & ComponentBase &
  FormComponentProps;

// Source hash: 549d75d8fca6c076aa9eb456caecdd81b5673c5b3d3f6d568eee68ea4b2a680b
