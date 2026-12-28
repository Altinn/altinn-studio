import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import {
  ComponentBase,
  FormComponentProps,
  IRawDataModelBinding,
  LabeledComponentProps,
  TRBFormComp,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';

export type CompBrokerFileTransferSerialized = {
  type: 'BrokerFileTransfer';
  textResourceBindings?: {
    checksumTitle?: ExprValToActualOrExpr<ExprVal.String>;
    checksumHelp?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBFormComp &
    TRBSummarizable &
    TRBLabel;
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: {
    fileTransferId: IRawDataModelBinding;
    fileTransferStatus: IRawDataModelBinding;
    fileName?: IRawDataModelBinding;
  };
  resourceId: string;
  hasCustomRecipients?: boolean;
  recipients?: ExprValToActualOrExpr<ExprVal.String>;
  metadata?: { [key: string]: ExprValToActualOrExpr<ExprVal.String> };
  checksumField?: 'optional' | 'required';
  disableVirusScan?: boolean;
  maxFileTransferSizeInMB?: number;
  hasCustomFileEndings?: boolean;
  validFileEndings?: string | string[];
} & ComponentBase &
  FormComponentProps &
  LabeledComponentProps;

// Source hash: 05b702ceccf320362d6775ce1514ac7500cdc6936416a9799720308b9ed173a9
