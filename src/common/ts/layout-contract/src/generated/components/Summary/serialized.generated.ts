import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export interface SummaryDisplayProperties {
  hideChangeButton?: boolean;
  hideValidationMessages?: boolean;
  useComponentGrid?: boolean;
  hideBottomBorder?: boolean;
  nextButton?: boolean;
}

export type CompSummarySerialized = {
  type: 'Summary';
  componentRef: string;
  largeGroup?: boolean;
  excludedChildren?: string[];
  textResourceBindings?: { returnToSummaryButtonTitle?: ExprValToActualOrExpr<ExprVal.String> };
  display?: SummaryDisplayProperties;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: b2a08e2d5bfcd6a370155f0c1702ca01f87c353ddeedd21f3fb2d17e92d6f154
