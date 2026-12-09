import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase, TRBSummarizable } from '../../common.generated';

export interface TabConfig {
  id: string;
  title: string;
  icon?: string;
  children: string[];
}

export type CompTabsSerialized = {
  type: 'Tabs';
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  textResourceBindings?: TRBSummarizable;
  size?: 'small' | 'medium' | 'large';
  defaultTab?: string;
  tabs: TabConfig[];
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 8d8a04c00487f381d593d4196ae2e69499cdb5f1e0860e54271e9f87b8625406
