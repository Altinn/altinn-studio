import { NEXT_V9_VERSION } from 'app-shared/constants';
import { altinnDocsUrl } from 'app-shared/ext-urls';
import { useAppVersionQuery } from 'app-shared/hooks/queries';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { isBelowSupportedVersion } from 'app-shared/utils/compareFunctions';

export type AppDocsPaths = {
  v8: string;
  v9: string;
};

/**
 * Returns the docs URL for the app's version. The v9 docs are organized differently from the v8 docs,
 * so each version has its own path. While the version is loading or unknown, the v8 path is used, because
 * the v8 docs also cover older apps.
 */
export const useAppDocsUrl = (paths: AppDocsPaths): string => {
  const { org, app } = useStudioEnvironmentParams();
  const { data: version } = useAppVersionQuery(org, app);
  const isV9 = !!version && !isBelowSupportedVersion(version.backendVersion, NEXT_V9_VERSION);
  return altinnDocsUrl({ relativeUrl: isV9 ? paths.v9 : paths.v8 });
};
