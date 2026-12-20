import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitForElementToBeRemoved } from '@testing-library/react';
import { ReleaseContainer } from './ReleaseContainer';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import {
  type ServicesContextProps,
  ServicesContextProvider,
} from 'app-shared/contexts/ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { repoStatus } from 'app-shared/mocks/mocks';
import userEvent from '@testing-library/user-event';
import { BuildResult, BuildStatus } from 'app-shared/types/Build';
import { FeatureFlagsContextProvider } from '@designer/feature-flags';
import type { OrgList } from 'app-shared/types/OrgList';
import { TestAppRouter } from '@designer/testing/testRoutingUtils';
import { app, org } from '@designer/testing/testids';
import { gitCommitPath } from 'app-shared/api/paths';
import type { CurrentBranchInfo } from 'app-shared/types/api/BranchTypes';
import type { BranchStatus } from 'app-shared/types/BranchStatus';

const renderReleaseContainer = (queries?: Partial<ServicesContextProps>) => {
  const allQueries: ServicesContextProps = {
    ...queriesMock,
    ...queries,
  };

  render(
    <FeatureFlagsContextProvider value={{ flags: [] }}>
      <TestAppRouter>
        <ServicesContextProvider {...allQueries} client={createQueryClientMock()}>
          <ReleaseContainer />
        </ServicesContextProvider>
      </TestAppRouter>
    </FeatureFlagsContextProvider>,
  );
};

describe('ReleaseContainer', () => {
  it('renders the component with a spinner', () => {
    renderReleaseContainer();
    expect(screen.getByText(textMock('app_release.release_tab_versions'))).toBeInTheDocument();
    expect(screen.getByText(textMock('app_create_release.check_status'))).toBeInTheDocument();

    const spinner = screen.getByText(textMock('app_create_release.loading'));
    expect(spinner).toBeInTheDocument();

    expect(screen.getByText(textMock('app_release.earlier_releases'))).toBeInTheDocument();
  });

  it('renders the branch the next version is built from', async () => {
    const mockGetBranchStatus = vi.fn().mockImplementation(() =>
      Promise.resolve({
        name: featureBranchName,
        commit: {
          id: featureCommitId,
          message: 'Add new page\n\nWith a longer description',
          timestamp: '2026-02-02T14:30:00Z',
        },
      }),
    );
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: getCurrentBranchMock(featureBranchName),
      getBranchStatus: mockGetBranchStatus,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(mockGetBranchStatus).toHaveBeenCalledWith(org, app, featureBranchName);
    expect(screen.getByText(textMock('app_release.build_source_title'))).toBeInTheDocument();
    expect(screen.getByText(featureBranchName)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Add new page' })).toHaveAttribute(
      'href',
      gitCommitPath(org, app, featureCommitId),
    );
  });

  it('renders an option to build release if branch commit differs from latest release commit', async () => {
    const user = userEvent.setup();
    const mockGetRepoStatus = vi.fn().mockImplementation(() => Promise.resolve(repoStatus));
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus('123')));
    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    const statusButton = screen.getByRole('button', {
      name: textMock('app_create_release.status_popover'),
    });
    await user.click(statusButton);
    expect(screen.getByText(textMock('app_create_release.ok'))).toBeInTheDocument();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();
    expect(mockGetBranchStatus).toHaveBeenCalledTimes(1);
  });

  it('informs the user that the branch must be shared when it does not exist in the remote repository', async () => {
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: getCurrentBranchMock(featureBranchName),
      getBranchStatus: vi.fn().mockImplementation(() => Promise.resolve('')),
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(screen.getByText(textMock('app_create_release.branch_not_shared'))).toBeInTheDocument();
    expect(
      screen.queryByLabelText(textMock('app_create_release.release_version_number')),
    ).not.toBeInTheDocument();
  });

  it('informs the user that the branch must be shared when it is removed from the remote repository before a build is started', async () => {
    const user = userEvent.setup();
    const createRelease = vi.fn();
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: getCurrentBranchMock(featureBranchName),
      getBranchStatus: vi
        .fn()
        .mockResolvedValueOnce(createBranchStatus(featureCommitId))
        .mockResolvedValueOnce(null),
      getAppStatus: () => Promise.resolve({ status: 'UnderDevelopment' }),
      createRelease,
    });

    await user.type(
      await screen.findByLabelText(textMock('app_create_release.release_version_number')),
      'v1',
    );
    await user.click(
      screen.getByRole('button', { name: textMock('app_create_release.build_version') }),
    );

    expect(
      await screen.findByText(textMock('app_create_release.branch_not_shared')),
    ).toBeInTheDocument();
    expect(createRelease).not.toHaveBeenCalled();
  });

  it('renders an error instead of a spinner when the current branch cannot be fetched', async () => {
    const getBranchStatus = vi.fn();
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: vi.fn().mockImplementation(() => Promise.reject(new Error())),
      getBranchStatus,
    });

    expect(
      await screen.findByText(textMock('app_create_release_errors.fetch_release_failed')),
    ).toBeInTheDocument();
    expect(screen.queryByText(textMock('app_create_release.loading'))).not.toBeInTheDocument();
    expect(getBranchStatus).not.toHaveBeenCalled();
  });

  it('renders an error instead of asking the user to share the branch when the branch status cannot be fetched', async () => {
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getBranchStatus: vi.fn().mockImplementation(() => Promise.reject(new Error())),
    });

    expect(
      await screen.findByText(textMock('app_create_release_errors.fetch_release_failed')),
    ).toBeInTheDocument();
    expect(
      screen.queryByText(textMock('app_create_release.branch_not_shared')),
    ).not.toBeInTheDocument();
  });

  it('renders an option to build release when the local repository status cannot be fetched', async () => {
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.reject(new Error())),
      getBranchStatus: vi
        .fn()
        .mockImplementation(() => Promise.resolve(createBranchStatus(featureCommitId))),
    });

    expect(
      await screen.findByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();
  });

  it('renders that there are no changes when an earlier release was built from the latest commit on the branch', async () => {
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: 'master-commit',
            tagName: 'v2',
            branch: 'master',
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
          {
            targetCommitish: featureCommitId,
            tagName: 'v1',
            branch: featureBranchName,
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
        ],
      }),
    );
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: getCurrentBranchMock(featureBranchName),
      getBranchStatus: vi
        .fn()
        .mockImplementation(() => Promise.resolve(createBranchStatus(featureCommitId))),
      getAppReleases: mockGetAppReleases,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(
      screen.getByText(textMock('app_create_release.no_changes_on_current_release')),
    ).toBeInTheDocument();
  });

  it('renders that the release is still building when a build of the latest commit on the branch is in progress', async () => {
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: featureCommitId,
            tagName: 'v1',
            branch: featureBranchName,
            build: { result: BuildResult.none, status: BuildStatus.inProgress },
          },
        ],
      }),
    );
    renderReleaseContainer({
      getRepoStatus: vi.fn().mockImplementation(() => Promise.resolve(repoStatus)),
      getCurrentBranch: getCurrentBranchMock(featureBranchName),
      getBranchStatus: vi
        .fn()
        .mockImplementation(() => Promise.resolve(createBranchStatus(featureCommitId))),
      getAppReleases: mockGetAppReleases,
    });

    expect(
      await screen.findByText(
        textMock('app_create_release.still_building_release', { version: 'v1' }),
      ),
    ).toBeInTheDocument();
  });

  it('renders status that latest commit on the branch is the same as commit for latest release', async () => {
    const user = userEvent.setup();
    const mockLatestCommit = '123';
    const mockTagName = 'v1';
    const mockGetRepoStatus = vi
      .fn()
      .mockImplementation(() =>
        Promise.resolve({ ...repoStatus, contentStatus: [{ filePath: '', fileStatus: '' }] }),
      );
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus(mockLatestCommit)));
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: mockLatestCommit,
            tagName: mockTagName,
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
        ],
      }),
    );
    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
      getAppReleases: mockGetAppReleases,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    const statusButton = screen.getByRole('button', {
      name: textMock('app_create_release.status_popover'),
    });
    await user.click(statusButton);
    expect(
      screen.getByText(textMock('app_create_release.local_changes_cant_build')),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('app_create_release.no_changes_on_current_release')),
    ).toBeInTheDocument();
  });

  it('renders an option to build release if Maskinporten scopes differ from latest release', async () => {
    const mockLatestCommit = '123';
    const mockTagName = 'v1';
    const mockGetRepoStatus = vi.fn().mockImplementation(() => Promise.resolve(repoStatus));
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus(mockLatestCommit)));
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: mockLatestCommit,
            tagName: mockTagName,
            buildInputs: { maskinportenScopes: ['altinn:serviceowner'] },
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
        ],
      }),
    );
    const mockGetSelectedMaskinportenScopes = vi.fn().mockImplementation(() =>
      Promise.resolve({
        scopes: [
          {
            scope: 'altinn:serviceowner',
            description: 'Brukes til å indikere at klienten er et tjenesteeiersystem.',
          },
          {
            scope: 'altinn:serviceowner/instances.read',
            description: 'Klienter kan lese data knyttet til alle appene til tjenesteeieren.',
          },
        ],
      }),
    );

    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
      getAppReleases: mockGetAppReleases,
      getOrgList: vi.fn().mockImplementation(() => Promise.resolve(orgListWithTestOrg)),
      getSelectedMaskinportenScopes: mockGetSelectedMaskinportenScopes,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(mockGetSelectedMaskinportenScopes).toHaveBeenCalled();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();
    expect(
      screen.queryByText(textMock('app_create_release.no_changes_on_current_release')),
    ).not.toBeInTheDocument();
  });

  it('renders an option to build release if latest release was built before Maskinporten scopes were stored', async () => {
    const mockLatestCommit = '123';
    const mockGetRepoStatus = vi.fn().mockImplementation(() => Promise.resolve(repoStatus));
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus(mockLatestCommit)));
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: mockLatestCommit,
            tagName: 'v1',
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
        ],
      }),
    );
    const mockGetSelectedMaskinportenScopes = vi.fn().mockImplementation(() =>
      Promise.resolve({
        scopes: [
          {
            scope: 'altinn:serviceowner',
            description: 'Brukes til å indikere at klienten er et tjenesteeiersystem.',
          },
        ],
      }),
    );

    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
      getAppReleases: mockGetAppReleases,
      getOrgList: vi.fn().mockImplementation(() => Promise.resolve(orgListWithTestOrg)),
      getSelectedMaskinportenScopes: mockGetSelectedMaskinportenScopes,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();
  });

  it('does not query Maskinporten scopes for apps outside service owner organizations', async () => {
    const mockLatestCommit = '123';
    const mockGetRepoStatus = vi.fn().mockImplementation(() => Promise.resolve(repoStatus));
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus(mockLatestCommit)));
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: mockLatestCommit,
            tagName: 'v1',
            build: { result: BuildResult.succeeded, status: BuildStatus.completed },
          },
        ],
      }),
    );
    const mockGetSelectedMaskinportenScopes = vi.fn();

    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
      getAppReleases: mockGetAppReleases,
      getOrgList: vi.fn().mockImplementation(() => Promise.resolve({ orgs: {} })),
      getSelectedMaskinportenScopes: mockGetSelectedMaskinportenScopes,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    expect(mockGetSelectedMaskinportenScopes).not.toHaveBeenCalled();
    expect(
      screen.getByText(textMock('app_create_release.no_changes_on_current_release')),
    ).toBeInTheDocument();
  });

  it('renders status that there local changes that will not be included in build if not pushed', async () => {
    const user = userEvent.setup();
    const mockGetRepoStatus = vi
      .fn()
      .mockImplementation(() =>
        Promise.resolve({ ...repoStatus, contentStatus: [{ filePath: '', fileStatus: '' }] }),
      );
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve(createBranchStatus('123')));
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [
          {
            targetCommitish: '122',
            tagName: 'v1',
            build: { result: BuildResult.succeeded },
          },
        ],
      }),
    );
    renderReleaseContainer({
      getRepoStatus: mockGetRepoStatus,
      getBranchStatus: mockGetBranchStatus,
      getAppReleases: mockGetAppReleases,
    });

    await waitForElementToBeRemoved(() =>
      screen.queryByText(textMock('app_create_release.loading')),
    );

    const statusButton = screen.getByRole('button', {
      name: textMock('app_create_release.status_popover'),
    });
    await user.click(statusButton);
    expect(
      screen.getByText(textMock('app_create_release.local_changes_can_build')),
    ).toBeInTheDocument();
  });
});

const featureBranchName = 'feature/new-page';
const featureCommitId = 'abc123def456';

const createBranchStatus = (commitId: string): BranchStatus => ({
  name: 'master',
  commit: {
    id: commitId,
    message: 'Latest change',
    timestamp: '2026-02-02T14:30:00Z',
    author: {},
    committer: {},
  },
});

const getCurrentBranchMock = (branchName: string) =>
  vi.fn().mockImplementation(() =>
    Promise.resolve<CurrentBranchInfo>({
      branchName,
      commitSha: featureCommitId,
      isTracking: true,
      remoteName: 'origin',
    }),
  );

const orgListWithTestOrg: OrgList = {
  orgs: {
    testOrg: {
      name: { nb: 'Testdepartementet' },
      logo: '',
      orgnr: '123456789',
      homepage: '',
      environments: [],
    },
  },
};
