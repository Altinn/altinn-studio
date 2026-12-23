import { describe, expect, it } from 'vitest';
import { org } from '@designer/testing/testids';
import {
  APP_DEVELOPMENT_BASENAME,
  DASHBOARD_BASENAME,
  ORG_LIBRARY_BASENAME,
  RESOURCEADM_BASENAME,
} from 'app-shared/constants';
import { RepositoryType } from '../types/global';
import repositoryKinds from '../../../../../../common/domain-tests/repository-kinds.json';
import { getRepositoryEditUrl, getRepositoryType } from './repository';

// The cases that the .NET and Go domain models are tested against too.
const typeByKind: Record<keyof typeof repositoryKinds, RepositoryType> = {
  app: RepositoryType.App,
  dataModels: RepositoryType.DataModels,
  content: RepositoryType.OrgLibrary,
  resources: RepositoryType.Resources,
};

describe('getRepositoryType', () => {
  const cases = Object.entries(typeByKind).flatMap(([kind, type]) =>
    repositoryKinds[kind as keyof typeof repositoryKinds].map((id) => ({ id, type })),
  );

  it.each(cases)('should return "$type" for $id', ({ id, type }) => {
    const [owner, name] = id.split('/');
    expect(getRepositoryType(owner, name)).toBe(type);
  });

  it('should ignore case, as Gitea does', () => {
    expect(getRepositoryType('TTD', 'ttd-content')).toBe(RepositoryType.OrgLibrary);
  });
});

describe('getRepositoryEditUrl', () => {
  it('should return the app development url for an app', () => {
    expect(getRepositoryEditUrl(org, 'some-app-name')).toBe(
      `${APP_DEVELOPMENT_BASENAME}/${org}/some-app-name`,
    );
  });

  it('should return the data model page url for the data models repository', () => {
    expect(getRepositoryEditUrl(org, `${org}-datamodels`)).toBe(
      `${APP_DEVELOPMENT_BASENAME}/${org}/${org}-datamodels/data-model`,
    );
  });

  it('should return the resource dashboard url for the resources repository', () => {
    expect(getRepositoryEditUrl(org, `${org}-resources`)).toBe(
      `${RESOURCEADM_BASENAME}/${org}/${org}-resources`,
    );
  });

  it('should return the organization library url for the content repository', () => {
    expect(getRepositoryEditUrl(org, `${org}-content`)).toBe(
      `${DASHBOARD_BASENAME}/${ORG_LIBRARY_BASENAME}/${org}`,
    );
  });
});
