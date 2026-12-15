import { NEXT_V9_VERSION } from 'app-shared/constants';
import type { AppVersion } from 'app-shared/types/AppVersion';
import { isBelowSupportedVersion } from 'app-shared/utils/compareFunctions';

/**
 * From v9 the app backend and the app frontend share a major version, and Designer's backend copies the
 * backend's major version into `frontendVersion`. The backend version therefore decides for both.
 * An unknown version counts as below v9.
 */
export const isAtLeastV9 = (version: AppVersion | undefined): boolean =>
  !!version && !isBelowSupportedVersion(version.backendVersion, NEXT_V9_VERSION);
