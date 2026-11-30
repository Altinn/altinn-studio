import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitForElementToBeRemoved, within } from '@testing-library/react';
import { PreviewControlHeader, type PreviewControlHeaderProps } from './PreviewControlHeader';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { renderWithProviders } from '../../../test/mocks';
import { app, org } from '@designer/testing/testids';
import userEvent from '@testing-library/user-event';
import { type LayoutSets } from 'app-shared/types/api/LayoutSetsResponse';
import { type ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { type QueryClient } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import { applicationMetadata } from 'app-shared/mocks/mocks';

// Move
vi.mock('app-shared/hooks/queries');

// Move
export const mockLayoutId: string = 'layout1';

vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual('react-router-dom')),
  useParams: () => ({
    org,
    app,
  }),
}));

const mockSetViewSize = vi.fn();
const mockHandleChangeLayoutSet = vi.fn();

export const layoutSet1NameMock = 'test-layout-set';
export const layoutSet2NameMock = 'test-layout-set-2';

export const layoutSetsMock: LayoutSets = [
  {
    id: layoutSet1NameMock,
    dataType: 'data-model',
    taskId: 'Task_1',
  },
  {
    id: layoutSet2NameMock,
    dataType: 'data-model-2',
    taskId: 'Task_2',
  },
];

const defaultProps: PreviewControlHeaderProps = {
  viewSize: 'desktop',
  setViewSize: mockSetViewSize,
  selectedLayoutSet: 'layoutSet1',
  handleChangeLayoutSet: mockHandleChangeLayoutSet,
};

describe('PreviewControlHeader', () => {
  afterEach(() => {
    localStorage.clear();
  });

  it('should render the spinner initially loading the component', () => {
    renderPreviewControlHeader();
    expect(screen.getByText(textMock('preview.loading_preview_controller'))).toBeInTheDocument();
  });

  it('should render the toggle buttons with the correct initial state', async () => {
    renderPreviewControlHeader();

    await waitForElementToBeRemoved(
      screen.queryByText(textMock('preview.loading_preview_controller')),
    );

    expect(
      screen.getByRole('radio', { name: textMock('preview.view_size_desktop') }),
    ).toBeChecked();
    expect(
      screen.getByRole('radio', { name: textMock('preview.view_size_mobile') }),
    ).not.toBeChecked();
  });

  it('should call setViewSize with "mobile" when the mobile button is clicked', async () => {
    const user = userEvent.setup();
    renderPreviewControlHeader();

    await waitForElementToBeRemoved(
      screen.queryByText(textMock('preview.loading_preview_controller')),
    );

    const mobileButton = screen.getByRole('radio', { name: textMock('preview.view_size_mobile') });
    await user.click(mobileButton);

    expect(mockSetViewSize).toHaveBeenCalledWith('mobile');
  });

  it('should render the layout sets in the select dropdown', () => {
    const queryClient: QueryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.LayoutSets, org, app], layoutSetsMock);
    renderPreviewControlHeader({ queryClient });

    const select = screen.getByRole('combobox', { name: textMock('preview.select_task') });
    const options = within(select).getAllByRole('option');

    expect(select).toHaveValue(layoutSetsMock[0].id);
    expect(options).toHaveLength(2);
    expect(options[0]).toHaveTextContent(layoutSetsMock[0].id);
    expect(options[1]).toHaveTextContent(layoutSetsMock[1].id);
  });

  it('should call handleChangeLayoutSet when a new layout set is selected', async () => {
    const user = userEvent.setup();

    const queryClient: QueryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.LayoutSets, org, app], layoutSetsMock);
    renderPreviewControlHeader({ queryClient });

    const select = screen.getByRole('combobox', { name: textMock('preview.select_task') });
    await user.selectOptions(select, layoutSetsMock[1].id);

    expect(mockHandleChangeLayoutSet).toHaveBeenCalledWith(layoutSetsMock[1].id);
    expect(mockHandleChangeLayoutSet).toHaveBeenCalledTimes(1);
  });

  it('should not render the layout sets dropdown if layoutSets is not available', () => {
    renderPreviewControlHeader();

    expect(
      screen.queryByRole('combobox', { name: textMock('preview.select_task') }),
    ).not.toBeInTheDocument();
  });

  it('lets the developer choose whom the user in preview acts for', async () => {
    const user = userEvent.setup();
    const queryClient: QueryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.LayoutSets, org, app], layoutSetsMock);
    renderPreviewControlHeader({ queryClient });

    const select = screen.getByRole('combobox', { name: textMock('preview.test_as') });
    expect(select).toHaveValue('automatic');
    await user.selectOptions(select, 'organization');

    expect(select).toHaveValue('organization');
    expect(localStorage.getItem(`previewParty:${org}/${app}`)).toBe('"organization"');
  });

  it('names the party it acts for automatically, the first the app lets start it', () => {
    const queryClient: QueryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.LayoutSets, org, app], layoutSetsMock);
    queryClient.setQueryData([QueryKey.AppMetadata, org, app], {
      ...applicationMetadata,
      partyTypesAllowed: {
        bankruptcyEstate: false,
        organisation: true,
        person: false,
        subUnit: false,
      },
    });
    renderPreviewControlHeader({ queryClient });

    const select = screen.getByRole('combobox', { name: textMock('preview.test_as') });
    expect(select).toHaveValue('automatic');
    expect(
      within(select).getByRole('option', {
        name: textMock('preview.test_as_automatic', {
          party: textMock('preview.test_as_organization'),
        }),
      }),
    ).toBeInTheDocument();
  });
});

type Props = {
  componentProps: Partial<PreviewControlHeaderProps>;
  queries?: Partial<ServicesContextProps>;
  queryClient?: QueryClient;
};

const renderPreviewControlHeader = (props: Partial<Props> = {}) => {
  const { componentProps, queries, queryClient } = props;

  return renderWithProviders(
    queries,
    queryClient,
  )(<PreviewControlHeader {...defaultProps} {...componentProps} />);
};
