import { RepositoryType } from '../types/global';
import {
  APP_DEVELOPMENT_BASENAME,
  DASHBOARD_BASENAME,
  ORG_LIBRARY_BASENAME,
  RESOURCEADM_BASENAME,
} from 'app-shared/constants';

type SharedRepositoryType = Exclude<RepositoryType, RepositoryType.App>;

/** What the names of the repositories that an organization's apps share add to the organization's name. */
export const sharedRepositorySuffixes: Record<SharedRepositoryType, string> = {
  [RepositoryType.DataModels]: '-datamodels',
  [RepositoryType.Resources]: '-resources',
  [RepositoryType.OrgLibrary]: '-content',
};

export function getSharedRepositoryName(org: string, type: SharedRepositoryType): string {
  return `${org}${sharedRepositorySuffixes[type]}`;
}

/**
 * Only the full name decides, as in RepositoryIdentifier in src/common: an app's name may end in the same suffixes.
 * Gitea compares names without regard to case.
 */
export function getRepositoryType(org: string, repoName: string): RepositoryType {
  const name = repoName.toLowerCase();
  const sharedTypes = Object.keys(sharedRepositorySuffixes) as SharedRepositoryType[];
  const isNamed = (type: SharedRepositoryType): boolean =>
    getSharedRepositoryName(org, type).toLowerCase() === name;
  return sharedTypes.find(isNamed) ?? RepositoryType.App;
}

export function getRepositoryEditUrl(org: string, repoName: string): string {
  switch (getRepositoryType(org, repoName)) {
    case RepositoryType.DataModels:
      return `${APP_DEVELOPMENT_BASENAME}/${org}/${repoName}/data-model`;
    case RepositoryType.Resources:
      return `${RESOURCEADM_BASENAME}/${org}/${repoName}`;
    case RepositoryType.OrgLibrary:
      return `${DASHBOARD_BASENAME}/${ORG_LIBRARY_BASENAME}/${org}`;
    default:
      return `${APP_DEVELOPMENT_BASENAME}/${org}/${repoName}`;
  }
}
