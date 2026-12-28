import {
  ComponentBase,
  FormComponentProps,
  HTMLAutoCompleteValues,
  LabeledComponentProps,
  SaveWhileTyping,
  TRBFormComp,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { IDataModelBindingsSimple } from '../../serialized-common.generated';

export type CompTextAreaSerialized = {
  type: 'TextArea';
  textResourceBindings?: TRBFormComp & TRBSummarizable & TRBLabel;
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsSimple;
  saveWhileTyping?: SaveWhileTyping;
  autocomplete?: HTMLAutoCompleteValues;
  maxLength?: number;
} & ComponentBase &
  FormComponentProps &
  LabeledComponentProps;

// Source hash: 5444fbe3c8e6cabbec0db8f9ee0bb783829a0f8a0d8c66d251da6bca8030e828
