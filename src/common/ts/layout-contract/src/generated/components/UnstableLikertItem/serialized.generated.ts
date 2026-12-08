import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type CompUnstableLikertItemSerialized = {
  type: 'UnstableLikertItem';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  key: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: a70b36d773d58aae18611ecae2b8cf26a41aefc3fd231ad213802cb67cb29544
