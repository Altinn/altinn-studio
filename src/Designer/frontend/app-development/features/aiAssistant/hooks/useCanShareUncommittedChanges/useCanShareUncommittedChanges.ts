import { useRepoMetadataQuery, useRepoStatusQuery } from 'app-shared/hooks/queries';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { hasUncommittedChanges } from 'app-shared/components/GiteaHeader/VersionControlButtons/utils/repoStatus';

export const useCanShareUncommittedChanges = (): boolean => {
  const { org, app } = useStudioEnvironmentParams();
  const { data: repoStatus } = useRepoStatusQuery(org, app);
  const { data: currentRepo } = useRepoMetadataQuery(org, app);
  return Boolean(currentRepo?.permissions?.push && repoStatus && hasUncommittedChanges(repoStatus));
};
