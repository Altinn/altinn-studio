import type { ILayoutSettings } from '@app/layout-contract/generated/common.generated';

import type { GlobalPageSettings } from 'src/features/form/ui/types';

export const defaultGlobalUiSettings: GlobalPageSettings = {
  hideCloseButton: false,
  showLanguageSelector: false,
  showExpandWidthButton: false,
  expandedWidth: false,
  showProgress: false,
  hideOptionalIndicator: false,
  requiredIndicatorStyle: 'tag',
  autoSaveBehavior: 'onChangeFormData',
  taskNavigation: [],
  navigationTitle: 'navigation.form_pages',
  validationOnNavigation: undefined,
  validateOnBackToSummary: undefined,
  hideAppNameInPdf: false,
};

export function getUiConfig() {
  return window.altinnAppGlobalData.ui;
}

/**
 * @see usePageSettings
 */
export function getGlobalUiSettings(): GlobalPageSettings {
  return {
    ...defaultGlobalUiSettings,
    ...getUiConfig().settings,
  };
}

/**
 * @see useCurrentUiFolderSettings
 */
export function getUiFolderSettings(folderId: string | undefined): ILayoutSettings | undefined {
  const folders = getUiConfig().folders;
  return folderId ? folders[folderId] : undefined;
}

export function getDefaultDataTypeFromUiFolder(uiFolder: string | undefined) {
  return uiFolder ? getUiFolderSettings(uiFolder)?.defaultDataType : undefined;
}
