import type { AppVersion } from 'app-shared/types/AppVersion';
import { NEXT_V9_VERSION } from 'app-shared/constants';
import { isBelowSupportedVersion } from 'app-shared/utils/compareFunctions';

export const isV9App = (version: AppVersion | undefined): boolean =>
  !!version && !isBelowSupportedVersion(version.frontendVersion, NEXT_V9_VERSION);
