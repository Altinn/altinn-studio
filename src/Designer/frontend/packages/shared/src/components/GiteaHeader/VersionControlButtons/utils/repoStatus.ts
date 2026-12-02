import { type RepoStatus } from 'app-shared/types/RepoStatus';

export const isMergeConflict = (repoStatus: RepoStatus): boolean =>
  repoStatus.hasMergeConflict || repoStatus.repositoryStatus === 'MergeConflict';

export const isCheckoutConflict = (repoStatus: RepoStatus): boolean =>
  repoStatus.repositoryStatus === 'CheckoutConflict';

export const toMergeConflictRepoStatus = (repoStatus: RepoStatus): RepoStatus => ({
  ...repoStatus,
  hasMergeConflict: true,
  repositoryStatus: 'MergeConflict',
});

// Ignored files are never shared.
export const hasUncommittedChanges = (repoStatus: RepoStatus): boolean =>
  repoStatus.contentStatus.some((file) => file.fileStatus !== 'Ignored');

// Commits that were not pushed are shared with the next share, and a branch that is not on Gitea has no count but is
// published by the next share.
export const hasChangesToShare = (repoStatus: RepoStatus): boolean =>
  hasUncommittedChanges(repoStatus) || repoStatus.aheadBy !== 0;

/**
 * Runs the preparation of a share, such as generating the data models, and gets the repo status after it.
 * Sharing must still be possible when the preparation fails.
 */
export const prepareShare = async (
  onBeforeShare: (() => Promise<void>) | undefined,
  refetchRepoStatus: () => Promise<{ data?: RepoStatus }>,
): Promise<RepoStatus | undefined> => {
  try {
    await onBeforeShare?.();
  } catch (error) {
    console.error(error);
  }
  const { data } = await refetchRepoStatus();
  return data;
};
