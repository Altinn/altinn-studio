import { ExprVal, ExprValToActualOrExpr } from '@app/layout-contract';
import { ComponentBase } from '@app/layout-contract/generated/common.generated';

export type CompUnstableLikertItemSerialized = {
  type: 'UnstableLikertItem';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  key: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: b64070d172cc32ced99591c8f9c034716ba2da64f5c1d19f67846caa2466f3c3
