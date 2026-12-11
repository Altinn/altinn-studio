import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitForElementToBeRemoved, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Dashboard } from './Dashboard';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { User } from 'app-shared/types/Repository';
import { SelectedContextType } from '../../enums/SelectedContextType';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { repository, searchRepositoryResponse } from 'app-shared/mocks/mocks';
import { DATA_MODEL_REPO_IDENTIFIER } from '../../constants';
import { renderWithProviders } from 'dashboard/testing/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';

const renderWithMockServices = (services?: Partial<ServicesContextProps>) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.CurrentUser], {
    id: 1,
    login: 'testuser',
    full_name: 'Test User',
  });
  queryClient.setQueryData(
    [QueryKey.Organizations],
    [
      {
        id: 1,
        username: 'testorg',
        full_name: 'Test Organization',
      },
    ],
  );

  return renderWithProviders(<Dashboard organizations={[]} user={{} as User} disableDebounce />, {
    queries: services,
    queryClient,
  });
};

const mockParams = vi.hoisted(() => ({ selectedContext: 'self' }));

vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual('react-router-dom')),
  useParams: () => mockParams,
}));

describe('Dashboard', () => {
  afterEach(() => {
    mockParams.selectedContext = SelectedContextType.Self;
  });

  it('searches without archived repositories until the user shows them', async () => {
    const user = userEvent.setup();
    const searchRepos = vi.fn().mockResolvedValue(searchRepositoryResponse);
    renderWithMockServices({ searchRepos });
    await waitForElementToBeRemoved(() => screen.queryAllByLabelText(textMock('general.loading')));

    expect(searchRepos).not.toHaveBeenCalledWith(
      expect.objectContaining({ includeArchived: true }),
    );

    await user.click(screen.getByRole('switch', { name: textMock('dashboard.show_archived') }));

    expect(searchRepos).toHaveBeenCalledWith(
      expect.objectContaining({ excludeNonAppRepos: true, includeArchived: true }),
    );
    expect(searchRepos).toHaveBeenCalledWith(
      expect.objectContaining({ keyword: DATA_MODEL_REPO_IDENTIFIER, includeArchived: true }),
    );
  });

  it('includes archived repositories in search results when the user shows them', async () => {
    const user = userEvent.setup();
    const searchRepos = vi.fn().mockResolvedValue(searchRepositoryResponse);
    renderWithMockServices({ searchRepos });

    await user.type(screen.getByRole('searchbox', { name: textMock('dashboard.search') }), 'app');
    await screen.findByRole('heading', { name: textMock('dashboard.search_result') });
    await user.click(screen.getByRole('switch', { name: textMock('dashboard.show_archived') }));

    expect(searchRepos).toHaveBeenCalledWith(
      expect.objectContaining({ keyword: 'app', includeArchived: true }),
    );
  });

  it('turns off showing archived repositories when the context changes', async () => {
    const user = userEvent.setup();
    const { rerender } = renderWithMockServices({
      searchRepos: vi.fn().mockResolvedValue(searchRepositoryResponse),
    });
    const showArchivedSwitch = () =>
      screen.getByRole('switch', { name: textMock('dashboard.show_archived') });

    await user.click(showArchivedSwitch());
    expect(showArchivedSwitch()).toBeChecked();

    mockParams.selectedContext = 'testorg';
    rerender(<Dashboard organizations={[]} user={{} as User} />);
    expect(showArchivedSwitch()).not.toBeChecked();

    mockParams.selectedContext = SelectedContextType.Self;
    rerender(<Dashboard organizations={[]} user={{} as User} />);
    expect(showArchivedSwitch()).not.toBeChecked();
  });

  it('should display favorite list with one item', async () => {
    renderWithMockServices({
      getStarredRepos: vi.fn().mockResolvedValue([{ ...repository, hasStarred: true }]),
    });

    await waitForElementToBeRemoved(() => screen.queryAllByLabelText(textMock('general.loading')));

    const starredHeading = screen.getByRole('heading', {
      name: textMock('dashboard.favorites'),
    });
    //eslint-disable-next-line testing-library/no-node-access
    const starredContainer = starredHeading.closest('div');
    const starredRepos = await within(starredContainer).findAllByTitle(
      textMock('dashboard.unstar', { appName: repository.name }),
    );

    expect(starredRepos).toHaveLength(1);
  });

  it('should display application list with one item', async () => {
    renderWithMockServices({
      searchRepos: vi.fn().mockResolvedValue({
        ...searchRepositoryResponse,
        data: [repository],
      }),
    });

    await waitForElementToBeRemoved(() => screen.queryAllByLabelText(textMock('general.loading')));

    const appsHeading = screen.getByRole('heading', { name: /apps/ });
    //eslint-disable-next-line testing-library/no-node-access
    const appsContainer = appsHeading.closest('div');
    const appRepos = within(appsContainer).getAllByTitle(
      textMock('dashboard.star', { appName: repository.name }),
    );

    expect(appRepos).toHaveLength(1);
  });

  it('should display data model list with one item', async () => {
    const appName = DATA_MODEL_REPO_IDENTIFIER;
    const dataModelsRepository = {
      ...repository,
      full_name: `ttd/${appName}`,
      name: appName,
    };

    renderWithMockServices({
      searchRepos: vi.fn().mockResolvedValue({
        ...searchRepositoryResponse,
        data: [dataModelsRepository],
      }),
    });

    await waitForElementToBeRemoved(() => screen.queryAllByLabelText(textMock('general.loading')));

    const dataModelHeading = screen.getByRole('heading', {
      name: textMock('dashboard.my_data_models'),
    });
    //eslint-disable-next-line testing-library/no-node-access
    const dataModelContainer = dataModelHeading.closest('div');
    const dataModelRepos = within(dataModelContainer).getAllByTitle(
      textMock('dashboard.star', { appName: appName }),
    );

    expect(dataModelRepos).toHaveLength(1);
  });
});
