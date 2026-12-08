import { ExprVal, ExprValToActualOrExpr } from '@app/layout-contract';
import { ComponentBase } from '@app/layout-contract/generated/common.generated';

export type CompUnstableLikertItemSerialized = {
  type: 'UnstableLikertItem';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: c0a05c1d7e8f07bf9be94234424bd845085b4503fcc0347446fbc45d4397349a
