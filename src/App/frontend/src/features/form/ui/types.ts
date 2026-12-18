// These types should ultimately be generated from the backend DTOs, but for now we define them manually here.
import type { RequiredIndicatorStyle } from '@app/form-component';
import type { ILayoutSettings, PageValidation } from '@app/layout-contract/generated/common.generated';

import type { ExprVal, ExprValToActualOrExpr } from 'src/features/expressions/types';

export type GlobalPageSettings = {
  hideCloseButton: boolean;
  showLanguageSelector: boolean;
  showExpandWidthButton: boolean;
  expandedWidth: boolean;
  showProgress: boolean;
  hideOptionalIndicator: boolean;
  requiredIndicatorStyle: RequiredIndicatorStyle;
  autoSaveBehavior: 'onChangeFormData' | 'onChangePage';
  navigationTitle: ExprValToActualOrExpr<ExprVal.String> | undefined;
  taskNavigation: (NavigationTask | NavigationReceipt)[];
  validationOnNavigation: PageValidation | undefined;
  validateOnBackToSummary: PageValidation | undefined;
  hideAppNameInPdf: ExprValToActualOrExpr<ExprVal.Boolean> | undefined;
};

export type NavigationReceipt = {
  id: string;
  name?: string;
  type: 'receipt';
};

export type NavigationTask = {
  id: string;
  name?: string;
  taskId: string;
};

export type UiConfig = {
  folders: Record<string, ILayoutSettings>;
  settings?: Partial<GlobalPageSettings>;
};
