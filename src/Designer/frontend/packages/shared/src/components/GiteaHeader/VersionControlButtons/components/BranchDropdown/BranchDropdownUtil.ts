import { DEFAULT_APP_BRANCH } from 'app-shared/constants';

export const orderBranchNames = (branchNames: string[]): string[] =>
  branchNames.includes(DEFAULT_APP_BRANCH)
    ? [DEFAULT_APP_BRANCH, ...branchNames.filter((name) => name !== DEFAULT_APP_BRANCH)]
    : branchNames;
