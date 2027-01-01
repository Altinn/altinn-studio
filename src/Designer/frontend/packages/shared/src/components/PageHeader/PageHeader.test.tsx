import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { PageHeader } from './PageHeader';
import { useMediaQuery } from '@designer/hooks';
import {
  ADMIN_BASENAME,
  APP_DASHBOARD_BASENAME,
  DASHBOARD_BASENAME,
  DISPLAY_NAME,
  ORG_LIBRARY_BASENAME,
} from 'app-shared/constants';
import { userLogoutAfterPath } from 'app-shared/api/paths';

const mockOrgSelect = vi.fn();
const mockUserSelect = vi.fn();

const organizationsMock = [
  { username: 'ttd', full_name: 'Testdepartementet', avatar_url: '', id: 1 },
  { username: 'skd', full_name: 'Skatteetaten', avatar_url: '', id: 2 },
];

const mockUser = {
  avatar_url: '',
  email: 'test@test.no',
  full_name: 'Test Testersen',
  id: 11,
  login: 'test',
  userType: 1,
};

vi.mock('@designer/hooks', async () => ({
  ...(await vi.importActual('@designer/hooks')),
  useMediaQuery: vi.fn(),
}));

const mockPlatformPermissions = { hasPlatformAccess: false };

vi.mock('app-shared/hooks/queries', async () => ({
  ...(await vi.importActual('app-shared/hooks/queries')),
  useOrganizationsQuery: () => ({ data: organizationsMock }),
  useUserQuery: () => ({ data: mockUser }),
  useUserPlatformPermissionsQuery: () => ({ data: mockPlatformPermissions }),
}));

const triggerButtonName = textMock('shared.header_user_for_org', {
  user: mockUser.full_name,
  org: organizationsMock[0].full_name,
});

describe('PageHeader', () => {
  beforeEach(() => {
    (useMediaQuery as Mock).mockReturnValue(false);
  });

  afterEach(() => {
    vi.resetAllMocks();
  });

  it('renders the app title in the header', () => {
    renderPageHeader();
    expect(screen.getByText(DISPLAY_NAME)).toBeInTheDocument();
  });

  it('includes the user settings link in the profile menu', async () => {
    const user = userEvent.setup();

    renderPageHeader();

    await user.click(screen.getByRole('button', { name: triggerButtonName }));

    const settingsLink = screen.getByRole('menuitem', { name: textMock('settings') });

    expect(settingsLink).toHaveAttribute('href', '/settings/ttd');
    const logoutLink = screen.getByRole('menuitem', { name: textMock('shared.header_logout') });
    expect(logoutLink).toHaveAttribute('href', userLogoutAfterPath());
  });

  it('renders org menu items in the profile menu', async () => {
    const user = userEvent.setup();
    renderPageHeader();

    await user.click(screen.getByRole('button', { name: triggerButtonName }));

    expect(screen.getByRole('menuitemradio', { name: 'Testdepartementet' })).toBeInTheDocument();
    expect(screen.getByRole('menuitemradio', { name: 'Skatteetaten' })).toBeInTheDocument();
  });

  it('calls onOrgSelect with the org when clicking an org menu item', async () => {
    const user = userEvent.setup();
    renderPageHeader();

    await user.click(screen.getByRole('button', { name: triggerButtonName }));
    await user.click(screen.getByRole('menuitemradio', { name: 'Skatteetaten' }));

    expect(mockOrgSelect).toHaveBeenCalledWith(organizationsMock[1]);
  });

  it('calls onUserSelect with the user when clicking the user menu item', async () => {
    const user = userEvent.setup();
    renderPageHeader();

    await user.click(screen.getByRole('button', { name: triggerButtonName }));
    await user.click(screen.getByRole('menuitemradio', { name: mockUser.full_name }));

    expect(mockUserSelect).toHaveBeenCalledWith(mockUser);
  });

  it('hides the center navigation on mobile', () => {
    (useMediaQuery as Mock).mockReturnValue(true);
    renderPageHeader();
    expect(
      screen.queryByRole('link', { name: textMock('dashboard.header_item_dashboard') }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: textMock('dashboard.header_item_library') }),
    ).not.toBeInTheDocument();
  });

  it('hides the platform nav link from users without platform access', () => {
    mockPlatformPermissions.hasPlatformAccess = false;
    renderPageHeader();
    expect(
      screen.queryByRole('link', { name: textMock('admin.platform.header_item') }),
    ).not.toBeInTheDocument();
  });

  it('renders the platform nav link for users with platform access', () => {
    mockPlatformPermissions.hasPlatformAccess = true;
    renderPageHeader();
    expect(
      screen.getByRole('link', { name: textMock('admin.platform.header_item') }),
    ).toHaveAttribute('href', `${ADMIN_BASENAME}/platform`);
    mockPlatformPermissions.hasPlatformAccess = false;
  });

  it('renders the dashboard nav link with correct href', () => {
    renderPageHeader();
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_dashboard') }),
    ).toHaveAttribute('href', '/dashboard/app-dashboard/ttd');
  });

  it('renders the library nav link with correct href', () => {
    renderPageHeader();
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_library') }),
    ).toHaveAttribute('href', '/dashboard/org-library/ttd');
  });

  it('renders the admin nav link with correct href', () => {
    renderPageHeader();
    expect(screen.getByRole('link', { name: textMock('admin.apps.title') })).toHaveAttribute(
      'href',
      '/admin/ttd',
    );
  });

  it('renders nav links without owner segment when owner is undefined', () => {
    render(
      <MemoryRouter>
        <PageHeader owner={undefined} onOrgSelect={mockOrgSelect} onUserSelect={mockUserSelect} />
      </MemoryRouter>,
    );
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_dashboard') }),
    ).toHaveAttribute('href', `/dashboard/app-dashboard/`);
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_library') }),
    ).toHaveAttribute('href', `/dashboard/org-library/`);
    expect(screen.getByRole('link', { name: textMock('admin.apps.title') })).toHaveAttribute(
      'href',
      '/admin/',
    );
  });

  it('uses "self" in nav link hrefs when owner is the current user', () => {
    render(
      <MemoryRouter>
        <PageHeader
          owner={mockUser.login}
          onOrgSelect={mockOrgSelect}
          onUserSelect={mockUserSelect}
        />
      </MemoryRouter>,
    );
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_dashboard') }),
    ).toHaveAttribute('href', '/dashboard/app-dashboard/self');
    expect(
      screen.getByRole('link', { name: textMock('dashboard.header_item_library') }),
    ).toHaveAttribute('href', '/dashboard/org-library/self');
  });

  describe('dashboard link active state', () => {
    const appDashboardBasePath = `${DASHBOARD_BASENAME}/${APP_DASHBOARD_BASENAME}`;

    it.each([
      [appDashboardBasePath, true],
      [`${appDashboardBasePath}/ttd`, true],
      [`${appDashboardBasePath}/ttd/apps`, true],
      [DASHBOARD_BASENAME, false],
      [`${DASHBOARD_BASENAME}/${ORG_LIBRARY_BASENAME}/ttd`, false],
    ])('path "%s" → dashboard link is active: %s', (path, expectedActive) => {
      renderPageHeader([path]);
      const dashboardLink = screen.getByText(textMock('dashboard.header_item_dashboard'));
      if (expectedActive) {
        expect(dashboardLink).toHaveClass('active');
      } else {
        expect(dashboardLink).not.toHaveClass('active');
      }
    });
  });

  describe('library link active state', () => {
    const orgLibraryBasePath = `${DASHBOARD_BASENAME}/${ORG_LIBRARY_BASENAME}`;

    it.each([
      [orgLibraryBasePath, true],
      [`${orgLibraryBasePath}/ttd`, true],
      [`${orgLibraryBasePath}/ttd/resources`, true],
      [DASHBOARD_BASENAME, false],
      [`${DASHBOARD_BASENAME}/${APP_DASHBOARD_BASENAME}/ttd`, false],
    ])('path "%s" → library link is active: %s', (path, expectedActive) => {
      renderPageHeader([path]);
      const libraryLink = screen.getByText(textMock('dashboard.header_item_library'));
      if (expectedActive) {
        expect(libraryLink).toHaveClass('active');
      } else {
        expect(libraryLink).not.toHaveClass('active');
      }
    });
  });

  describe('admin link active state', () => {
    it.each([
      [ADMIN_BASENAME, true],
      [`${ADMIN_BASENAME}/ttd`, true],
      [`${ADMIN_BASENAME}/ttd/apps`, true],
      ['/administer', false],
      ['/admin-old', false],
      ['/dashboard', false],
    ])('path "%s" → admin link is active: %s', (path, expectedActive) => {
      renderPageHeader([path]);
      const adminLink = screen.getByText(textMock('admin.apps.title'));
      if (expectedActive) {
        expect(adminLink).toHaveClass('active');
      } else {
        expect(adminLink).not.toHaveClass('active');
      }
    });
  });
});

const renderPageHeader = (initialEntries?: string[]) => {
  if (initialEntries?.[0]) {
    Object.defineProperty(window, 'location', {
      writable: true,
      configurable: true,
      value: { ...window.location, pathname: initialEntries[0] },
    });
  }
  return render(
    <MemoryRouter initialEntries={initialEntries}>
      <PageHeader owner='ttd' onOrgSelect={mockOrgSelect} onUserSelect={mockUserSelect} />
    </MemoryRouter>,
  );
};
