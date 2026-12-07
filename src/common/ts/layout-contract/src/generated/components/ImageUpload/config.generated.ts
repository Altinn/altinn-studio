import {
  ComponentBase,
  FormComponentProps,
  IDataModelBindingsSimple,
  ISummaryOverridesCommon,
  LabeledComponentProps,
  TRBFormComp,
  TRBLabel,
  TRBSummarizable,
} from '../../common.generated';
import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { CompCategory } from '../../../types';

export interface CompImageUploadExternal
  extends ComponentBase, FormComponentProps, LabeledComponentProps {
  type: 'ImageUpload';
  textResourceBindings?: TRBFormComp & TRBSummarizable & TRBLabel;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  crop?: CropConfig;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings?: IDataModelBindingsSimple;
}

export type CropConfig = CropConfigCircle | CropConfigRect;

export interface CropConfigCircle {
  shape: 'circle';
  diameter?: number;
}

export interface CropConfigRect {
  shape: 'rectangle';
  width?: number;
  height?: number;
}

export interface ImageUploadSummaryOverrides extends ISummaryOverridesCommon {
  showNextButton?: boolean;
}

export type ImageUploadSummaryOverridesWithRef =
  | ({ componentId: string } & ImageUploadSummaryOverrides)
  | ({ componentType: 'ImageUpload' } & ImageUploadSummaryOverrides);

export const componentConfig = {
  category: CompCategory.Form,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInTabs: true,
    renderInCards: true,
    renderInCardsMedia: false,
  },
  behaviors: {
    isSummarizable: true,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: true,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompImageUploadExternal;
  summaryOverrides: ImageUploadSummaryOverrides;
  summaryOverridesWithRef: ImageUploadSummaryOverridesWithRef;
};

// Source hash: 308f4fd92b3f123928cf2057db60ba963d90102bfe2a5b19b84d2ffe5e7e7da0
