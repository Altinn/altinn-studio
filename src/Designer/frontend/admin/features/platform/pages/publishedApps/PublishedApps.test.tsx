import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClientProvider } from '@tanstack/react-query';
import type * as Networking from 'app-shared/utils/networking';
import { get } from 'app-shared/utils/networking';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';
import { platformPublishedAppsPath } from 'admin/features/platform/utils/apiPaths';
import { PublishedApps } from './PublishedApps';

vi.mock('app-shared/utils/networking', async (importOriginal) => ({
  ...(await importOriginal<typeof Networking>()),
  get: vi.fn(),
}));
vi.mock('react-chartjs-2');

const publishedApps: PlatformPublishedApps = {
  environment: 'production',
  countedAt: '2026-12-04T04:00:00Z',
  periodStart: '2026-12-02',
  coversPeriod: true,
  appCount: 150,
  serviceOwners: [
    { org: 'nav', appCount: 30, countedOn: '2026-12-03', appCountAtPeriodStart: 30 },
    { org: 'ssb', appCount: 120, countedOn: '2026-12-04', appCountAtPeriodStart: 110 },
  ],
  // The backend dates each count as the day before the night it was made.
  history: [
    { date: '2026-12-02', appCount: 140, addedCount: 5, removedCount: 1, notCounted: [] },
    { date: '2026-12-03', appCount: 150, addedCount: 12, removedCount: 2, notCounted: [] },
  ],
};

const notCounted: PlatformPublishedApps = {
  environment: 'tt02',
  countedAt: null,
  periodStart: null,
  coversPeriod: false,
  appCount: 0,
  serviceOwners: [],
  history: [],
};

const renderPublishedApps = (url = '/') =>
  render(
    <MemoryRouter initialEntries={[url]}>
      <QueryClientProvider client={createQueryClientMock()}>
        <PublishedApps />
      </QueryClientProvider>
    </MemoryRouter>,
  );

const mockResponse = (data: PlatformPublishedApps) => vi.mocked(get).mockResolvedValue(data);

describe('PublishedApps', () => {
  afterEach(() => vi.clearAllMocks());

  it('fetches production for the last six months by default', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    await screen.findByText(textMock('admin.platform.summary.apps'));
    expect(get).toHaveBeenCalledWith(platformPublishedAppsPath('production', 6), expect.anything());
  });

  it('shows one row per service owner, most apps first, with the change in the period', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    const rows = (await screen.findAllByRole('row')).slice(1);
    expect(within(rows[0]).getByText('ssb')).toBeInTheDocument();
    expect(within(rows[0]).getByText('120')).toBeInTheDocument();
    expect(within(rows[0]).getByText('+10')).toBeInTheDocument();
    expect(within(rows[1]).getByText('nav')).toBeInTheDocument();
    expect(within(rows[1]).getByText('0')).toBeInTheDocument();
  });

  it('does not link to the service owners own pages', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    await screen.findByText('ssb');
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('tells which service owners did not answer at the latest count', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    expect(
      await screen.findByText(textMock('admin.platform.stale', { count: 1, orgs: 'nav' })),
    ).toBeInTheDocument();
  });

  it('filters the service owners by the search', async () => {
    const user = userEvent.setup();
    mockResponse(publishedApps);
    renderPublishedApps();

    await user.type(
      await screen.findByRole('searchbox', {
        name: textMock('admin.platform.service_owners.search'),
      }),
      'SS',
    );

    expect(screen.getByText('ssb')).toBeInTheDocument();
    expect(screen.queryByText('nav')).not.toBeInTheDocument();
  });

  it('fetches the environment of the selected tab', async () => {
    const user = userEvent.setup();
    mockResponse(publishedApps);
    renderPublishedApps();

    await user.click(
      screen.getByRole('tab', {
        name: textMock('admin.environment.name', { environment: 'tt02' }),
      }),
    );

    await waitFor(() =>
      expect(get).toHaveBeenCalledWith(platformPublishedAppsPath('tt02', 6), expect.anything()),
    );
    expect(
      await screen.findByRole('tabpanel', {
        name: textMock('admin.environment.name', { environment: 'tt02' }),
      }),
    ).toHaveTextContent('ssb');
  });

  it('does not warn when every service owner answered at the latest count', async () => {
    mockResponse({
      ...publishedApps,
      serviceOwners: publishedApps.serviceOwners.map((owner) => ({
        ...owner,
        countedOn: '2026-12-04',
      })),
    });

    renderPublishedApps();

    await screen.findByText('ssb');
    expect(screen.queryByText(/admin\.platform\.stale/)).not.toBeInTheDocument();
  });

  it('shows the total and the new and removed apps after the first day of the period', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    expect(await screen.findByText('150')).toBeInTheDocument();
    expect(screen.getByText('12')).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.platform.summary.removed', { formatted: '2' })),
    ).toBeInTheDocument();
  });

  it('names the selected period when the counts cover it', async () => {
    mockResponse(publishedApps);

    renderPublishedApps('/?months=24');

    const period = textMock('admin.platform.summary.period_years', { count: 2 });
    expect(
      await screen.findByText(textMock('admin.platform.summary.added', { period })),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.platform.summary.apps_change', { change: '+10', period })),
    ).toBeInTheDocument();
    expect(screen.queryByText(/admin\.platform\.chart\.since/)).not.toBeInTheDocument();
    expect(screen.getByText(textMock('admin.platform.chart.counted_nightly'))).toBeInTheDocument();
  });

  it('names the first day instead when counting started inside the period', async () => {
    mockResponse({ ...publishedApps, coversPeriod: false });

    renderPublishedApps();

    const period = textMock('admin.platform.summary.period_since', { date: '2. desember 2026' });
    expect(
      await screen.findByText(textMock('admin.platform.summary.added', { period })),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.platform.summary.apps_change', { change: '+10', period })),
    ).toBeInTheDocument();
    expect(screen.getByText(/admin\.platform\.chart\.since/)).toBeInTheDocument();
  });

  it('keeps the period select and the search while another period loads', async () => {
    const user = userEvent.setup();
    mockResponse(publishedApps);
    renderPublishedApps();
    await user.type(
      await screen.findByRole('searchbox', {
        name: textMock('admin.platform.service_owners.search'),
      }),
      'ssb',
    );
    vi.mocked(get).mockReturnValue(new Promise(() => {}));

    await user.selectOptions(
      screen.getByRole('combobox', { name: textMock('admin.platform.period') }),
      '12',
    );

    await waitFor(() =>
      expect(get).toHaveBeenCalledWith(
        platformPublishedAppsPath('production', 12),
        expect.anything(),
      ),
    );
    expect(screen.getByRole('combobox', { name: textMock('admin.platform.period') })).toHaveValue(
      '12',
    );
    expect(
      screen.getByRole('searchbox', { name: textMock('admin.platform.service_owners.search') }),
    ).toHaveValue('ssb');
  });

  it('offers periods from one month to three years', async () => {
    mockResponse(publishedApps);

    renderPublishedApps();

    const select = await screen.findByRole('combobox', { name: textMock('admin.platform.period') });
    expect(
      within(select)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual([
      textMock('admin.platform.period_months', { count: 1 }),
      textMock('admin.platform.period_months', { count: 3 }),
      textMock('admin.platform.period_months', { count: 6 }),
      textMock('admin.platform.period_months', { count: 12 }),
      textMock('admin.platform.period_years', { count: 2 }),
      textMock('admin.platform.period_years', { count: 3 }),
    ]);
  });

  it('fetches the selected period', async () => {
    const user = userEvent.setup();
    mockResponse(publishedApps);
    renderPublishedApps();

    await user.selectOptions(
      await screen.findByRole('combobox', { name: textMock('admin.platform.period') }),
      '12',
    );

    await waitFor(() =>
      expect(get).toHaveBeenCalledWith(
        platformPublishedAppsPath('production', 12),
        expect.anything(),
      ),
    );
  });

  it('falls back to production and six months when the query string holds other values', async () => {
    mockResponse(publishedApps);

    renderPublishedApps('/?environment=%22at22%22&months=4');

    await screen.findByText('ssb');
    expect(get).toHaveBeenCalledWith(platformPublishedAppsPath('production', 6), expect.anything());
  });

  it('tells when the apps of the environment are not counted yet', async () => {
    mockResponse(notCounted);

    renderPublishedApps();

    expect(await screen.findByText(textMock('admin.platform.not_counted'))).toBeInTheDocument();
  });

  it('tells the user when the platform view is not for them', async () => {
    vi.mocked(get).mockRejectedValue(createApiErrorMock(ServerCodes.Forbidden));

    renderPublishedApps();

    expect(await screen.findByText(textMock('admin.platform.missing_rights'))).toBeInTheDocument();
  });

  it('shows an error when the counts cannot be fetched', async () => {
    vi.mocked(get).mockRejectedValue(createApiErrorMock(ServerCodes.InternalServerError));

    renderPublishedApps();

    expect(await screen.findByText(textMock('admin.platform.error'))).toBeInTheDocument();
  });
});
