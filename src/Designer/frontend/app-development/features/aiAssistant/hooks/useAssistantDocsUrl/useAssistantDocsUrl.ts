import { useAppVersionQuery } from 'app-shared/hooks/queries';
import { isV9App } from '../../utils/appVersionUtils';

export const assistantDocsUrls = {
  v8: 'https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/assistant/',
  v9: 'https://docs.altinn.studio/nb/altinn-studio/v9/getting-started/ai/assistant/',
};

export const useAssistantDocsUrl = (org: string, app: string): string => {
  const { data: version } = useAppVersionQuery(org, app);
  return isV9App(version) ? assistantDocsUrls.v9 : assistantDocsUrls.v8;
};
