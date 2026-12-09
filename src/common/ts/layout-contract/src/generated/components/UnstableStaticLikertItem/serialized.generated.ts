import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type CompUnstableStaticLikertItemSerialized = {
  type: 'UnstableStaticLikertItem';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  key: string;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 59606cb8fa40ab90586bd99479ea0f5a91c43f287fbaaa4e95968c22ef4267ea
