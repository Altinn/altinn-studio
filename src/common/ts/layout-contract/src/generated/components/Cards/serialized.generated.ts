import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBSummarizable } from '../../common.generated';

export interface CardConfig {
  media?: string;
  title?: string;
  description?: string;
  footer?: string;
  children?: string[];
}

export type CardsColor = 'neutral' | 'subtle';

export type CardsMediaPosition = 'top' | 'bottom';

export type CompCardsSerialized = {
  type: 'Cards';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable;
  mediaPosition?: CardsMediaPosition;
  minMediaHeight?: string;
  minWidth?: string;
  color: CardsColor;
  cards: CardConfig[];
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 377355fcbe388209d3880ac4f70758c046bfd3fd50cc7b17a5919464b74ccc9a
