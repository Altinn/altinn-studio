import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBSummarizable } from '../../common.generated';

export type CompGroupSerialized = {
  type: 'Group';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: {
    title?: ExprValToActualOrExpr<ExprVal.String>;
    description?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  } & TRBSummarizable;
  groupingIndicator?: 'indented' | 'panel';
  children: string[];
  headingLevel?: 2 | 3 | 4 | 5 | 6;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 39656e198c302e3ffe6a9a9d846ebc04c27a89453df40fbce7e00c65b502d36c
