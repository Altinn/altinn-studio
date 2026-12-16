import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Mock } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ResourcesRepoList } from './ResourcesRepoList';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { useParams } from 'react-router-dom';
import type { User } from 'app-shared/types/Repository';
import { MockServicesContextWrapper } from 'dashboard/dashboardTestUtils';

const originalWindowLocation = window.location;
const user = userEvent.setup();

const searchReposResponse = {
  data: [{ name: 'ttd-resources' } as any],
  ok: true,
  totalCount: 1,
  totalPages: 1,
};
const resourceTitle = 'Test ressurs';
const getResourceListResponse = [
  {
    title: {
      nb: resourceTitle,
      nn: '',
      en: '',
    },
    createdBy: '',
    lastChanged: new Date(),
    identifier: 'test-ressurs',
    environments: ['gitea'],
  },
];

vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual('react-router-dom')),
  useParams: vi.fn(),
}));

const renderWithMockServices = (services?: Partial<ServicesContextProps>) => {
  render(
    <MockServicesContextWrapper customServices={services}>
      <ResourcesRepoList
        user={{ id: 1 } as User}
        organizations={[
          {
            username: 'ttd',
            full_name: 'Testdepartementet',
            avatar_url: '',
            id: 1,
          },
        ]}
      />
    </MockServicesContextWrapper>,
  );
};

describe('RepoList', () => {
  beforeEach(() => {
    delete window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: {
        ...originalWindowLocation,
        assign: vi.fn(),
      },
    });
  });
  afterEach(() => {
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: originalWindowLocation,
    });
  });

  test('Should not show resources when only another repository matches the search', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    const getResourceList = vi.fn().mockResolvedValue(getResourceListResponse);
    const searchRepos = vi
      .fn()
      .mockResolvedValue({ ...searchReposResponse, data: [{ name: 'other-resources' } as any] });
    renderWithMockServices({ searchRepos, getResourceList });

    await waitFor(() => expect(searchRepos).toHaveBeenCalled());
    await act(() => new Promise((resolve) => setTimeout(resolve, 50)));

    expect(getResourceList).not.toHaveBeenCalled();
    expect(
      screen.queryByText(textMock('dashboard.org_resources', { orgName: 'Testdepartementet' })),
    ).not.toBeInTheDocument();
  });

  test('Should show spinner on loading', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () => Promise.resolve(getResourceListResponse),
    });

    await waitFor(() => {
      expect(screen.getByText(textMock('dashboard.loading_resource_list'))).toBeInTheDocument();
    });
  });

  test('Should show error when loading fails', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () => Promise.reject(),
    });

    await waitFor(() => {
      expect(screen.getByText(textMock('dashboard.resource_list_load_error'))).toBeInTheDocument();
    });
  });

  test('Should show correct header', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () => Promise.resolve(getResourceListResponse),
    });
    await waitFor(() => {
      expect(screen.getByTestId('resource-table-wrapper')).toBeInTheDocument();
    });

    expect(
      screen.getByText(textMock('dashboard.org_resources', { orgName: 'Testdepartementet' })),
    ).toBeInTheDocument();
  });

  test('Should have link to resources dashboard', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () => Promise.resolve(getResourceListResponse),
    });
    await waitFor(() => {
      expect(screen.getByTestId('resource-table-wrapper')).toBeInTheDocument();
    });

    expect(
      screen.getByRole('link', { name: textMock('dashboard.go_to_resources') }),
    ).toHaveAttribute('href', '/resourceadm/ttd/ttd-resources');
  });

  test('Should hide inactive resources until the switch is turned on', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    const deprecatedResourceTitle = 'Utgått ressurs';
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () =>
        Promise.resolve([
          ...getResourceListResponse,
          {
            ...getResourceListResponse[0],
            title: { nb: deprecatedResourceTitle, nn: '', en: '' },
            identifier: 'utgatt-ressurs',
            status: 'Deprecated',
          },
        ]),
    });
    await waitFor(() => {
      expect(screen.getByTestId('resource-table-wrapper')).toBeInTheDocument();
    });

    expect(screen.getByText(resourceTitle)).toBeInTheDocument();
    expect(screen.queryByText(deprecatedResourceTitle)).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('switch', { name: textMock('dashboard.resource_table_show_inactive') }),
    );

    expect(screen.getByText(deprecatedResourceTitle)).toBeInTheDocument();
    expect(
      screen.getByRole('heading', {
        name: textMock('dashboard.resource_table_num_resources', { num: 2 }),
        level: 3,
      }),
    ).toBeInTheDocument();
  });

  test('Should navigate to resourceadm editor on resource edit click', async () => {
    (useParams as Mock).mockReturnValue({
      selectedContext: 'ttd',
    });
    renderWithMockServices({
      searchRepos: () => Promise.resolve(searchReposResponse),
      getResourceList: () => Promise.resolve(getResourceListResponse),
    });
    await waitFor(() => {
      expect(screen.getByTestId('resource-table-wrapper')).toBeInTheDocument();
    });

    await user.click(
      screen.getByText(
        textMock('dashboard.resource_table_row_edit', { resourceName: resourceTitle }),
      ),
    );

    expect(window.location.assign).toHaveBeenCalledWith(
      '/resourceadm/ttd/ttd-resources/resource/test-ressurs/about',
    );
  });
});
