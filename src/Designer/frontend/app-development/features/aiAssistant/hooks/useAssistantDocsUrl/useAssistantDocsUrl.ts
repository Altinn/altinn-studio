import { useAppVersionQuery } from 'app-shared/hooks/queries';
import { altinnDocsUrl } from 'app-shared/ext-urls';
import { isV9App } from '../../utils/appVersionUtils';

export const assistantDocsUrls = {
  v8: altinnDocsUrl({ relativeUrl: 'altinn-studio/v8/guides/development/assistant/' }),
  v9: altinnDocsUrl({ relativeUrl: 'altinn-studio/v9/getting-started/ai/assistant/' }),
};

export const useAssistantDocsUrl = (org: string, app: string): string => {
  const { data: version } = useAppVersionQuery(org, app);
  return isV9App(version) ? assistantDocsUrls.v9 : assistantDocsUrls.v8;
};
