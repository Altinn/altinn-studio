import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export interface ISandboxProperties {
  allowPopups?: boolean;
  allowPopupsToEscapeSandbox?: boolean;
}

export type CompIFrameSerialized = {
  type: 'IFrame';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  sandbox?: ISandboxProperties;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 31ba9614a0daa12241e05704a59d197963598f593540caee87ab77815830b922
