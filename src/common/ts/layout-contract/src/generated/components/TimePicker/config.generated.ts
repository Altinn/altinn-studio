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

export interface CompTimePickerExternal
  extends ComponentBase, FormComponentProps, LabeledComponentProps {
  type: 'TimePicker';
  textResourceBindings?: TRBFormComp & TRBSummarizable & TRBLabel;
  renderAsSummary?: boolean;
  forceShowInSummary?: ExprValToActualOrExpr<ExprVal.Boolean>;
  required?: ExprValToActualOrExpr<ExprVal.Boolean>;
  readOnly?: ExprValToActualOrExpr<ExprVal.Boolean>;
  removeWhenHidden?: ExprValToActualOrExpr<ExprVal.Boolean>;
  dataModelBindings: IDataModelBindingsSimple;
  autocomplete?: 'time';
  format?: 'HH:mm' | 'HH:mm:ss' | 'hh:mm a' | 'hh:mm:ss a';
  minTime?: ExprValToActualOrExpr<ExprVal.String> | string;
  maxTime?: ExprValToActualOrExpr<ExprVal.String> | string;
}

export interface TimePickerSummaryOverrides extends ISummaryOverridesCommon {
  showNextButton?: boolean;
}

export type TimePickerSummaryOverridesWithRef =
  | ({ componentId: string } & TimePickerSummaryOverrides)
  | ({ componentType: 'TimePicker' } & TimePickerSummaryOverrides);

export const componentConfig = {
  category: CompCategory.Form,
  availability: 'configurable',
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInCards: true,
    renderInCardsMedia: false,
    renderInTabs: true,
  },
  behaviors: {
    isSummarizable: true,
    canHaveLabel: false,
    canHaveOptions: false,
    canHaveAttachments: false,
  },
} as const;

export type TypeConfig = {
  category: typeof componentConfig.category;
  availability: typeof componentConfig.availability;
  layout: CompTimePickerExternal;
  summaryOverrides: TimePickerSummaryOverrides;
  summaryOverridesWithRef: TimePickerSummaryOverridesWithRef;
};

// Source hash: 614a141aecccec5d800a8b81b111206e3cbef13fdc5479ac6db8749b57f22909
