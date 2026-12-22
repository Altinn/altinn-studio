import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import type { UseMutationResult, QueryClient } from '@tanstack/react-query';
import { SetupTabInputFields } from './SetupTabInputFields';
import type { SetupTabInputFieldsProps } from './SetupTabInputFields';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { renderWithProviders } from 'app-development/test/mocks';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { useAppMetadataMutation } from 'app-development/hooks/mutations';
import type { ApplicationMetadata } from 'app-shared/types/ApplicationMetadata';
import { mockAppMetadata } from 'app-development/test/applicationMetadataMock';
import userEvent from '@testing-library/user-event';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { AppVersion } from 'app-shared/types/AppVersion';
import { app, org } from '@designer/testing/testids';

vi.mock('app-development/hooks/mutations/useAppMetadataMutation');
const updateAppMetadataMutation = vi.fn();
const mockUpdateAppMetadataMutation = useAppMetadataMutation as MockedFunction<
  typeof useAppMetadataMutation
>;
mockUpdateAppMetadataMutation.mockReturnValue({
  mutate: updateAppMetadataMutation,
} as unknown as UseMutationResult<void, Error, ApplicationMetadata, unknown>);

describe('SetupTabInputFields', () => {
  it('does not display an error message when validTo is a later date than validFrom', () => {
    renderSetupTabInputFields();
    const errorText = screen.queryByText(textMock('app_settings.setup_tab_start_before_end'));
    expect(errorText).not.toBeInTheDocument();
  });

  it('loads the "autoDeleteOnProcessEnd" value correctly', () => {
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_autoDeleteOnProcessEnd'),
    );
    expect(switchInput).toBeChecked();
  });

  it('calls the "updateAppMetadataMutation" function when updating "autoDeleteOnProcessEnd" switch', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_autoDeleteOnProcessEnd'),
    );
    expect(switchInput).toBeChecked();
    await user.click(switchInput);

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      autoDeleteOnProcessEnd: false,
    });
  });

  it('loads the "messageBoxConfig.hideSettings.hideAlways" value correctly', () => {
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_messageBoxConfig_hideSettings_hideAlways'),
    );
    expect(switchInput).toBeChecked();
  });

  it('calls the "updateAppMetadataMutation" function when updating "messageBoxConfig.hideSettings.hideAlways" switch', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_messageBoxConfig_hideSettings_hideAlways'),
    );
    expect(switchInput).toBeChecked();
    await user.click(switchInput);

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      messageBoxConfig: {
        ...mockAppMetadata.messageBoxConfig,
        hideSettings: {
          ...mockAppMetadata.messageBoxConfig?.hideSettings,
          hideAlways: false,
        },
      },
    });
  });

  it('loads the "copyInstanceSettings.enabled" value correctly', () => {
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_copyInstanceSettings_enabled'),
    );
    expect(switchInput).toBeChecked();
  });

  it('calls the "updateAppMetadataMutation" function when updating "copyInstanceSettings.enabled" switch', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields();

    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_copyInstanceSettings_enabled'),
    );
    expect(switchInput).toBeChecked();
    await user.click(switchInput);

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      copyInstanceSettings: {
        ...mockAppMetadata.copyInstanceSettings,
        enabled: false,
      },
    });
  });

  it('loads the "onEntry.show" value correctly', () => {
    renderSetupTabInputFields();
    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_onEntry_show'),
    );
    expect(switchInput).toBeChecked();
  });

  it('calls the "updateAppMetadataMutation" function with correct data when the user clicks the "onEntry.show" switch', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields();

    const switchInput = screen.getByLabelText(
      textMock('app_settings.setup_tab_switch_onEntry_show'),
    );
    expect(switchInput).toBeChecked();
    await user.click(switchInput);

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      onEntry: undefined,
    });
  });

  it('shows the "showFullNationalIdentityNumber" switch, off by default, in an app that reads the setting', () => {
    renderSetupTabInputFields({ appVersion: supportedAppVersion });
    const switchInput = getShowFullNationalIdentityNumberSwitch();
    expect(switchInput).not.toBeChecked();
    expect(
      screen.getByText(
        textMock('app_settings.setup_tab_switch_showFullNationalIdentityNumber_description'),
      ),
    ).toBeInTheDocument();
  });

  it.each([
    ['a v8 app', '8.0.0', '4.0.0'],
    ['a v9 app too old to read the setting', '9.0.0-preview.20', '9'],
  ])(
    'does not show the "showFullNationalIdentityNumber" switch in %s',
    (_, backendVersion, frontendVersion) => {
      renderSetupTabInputFields({ appVersion: { backendVersion, frontendVersion } });
      expect(
        screen.queryByLabelText(
          textMock('app_settings.setup_tab_switch_showFullNationalIdentityNumber'),
        ),
      ).not.toBeInTheDocument();
    },
  );

  it('does not show the "showFullNationalIdentityNumber" switch while the app version loads', () => {
    renderSetupTabInputFields({
      queries: { getAppVersion: () => new Promise<AppVersion>(() => {}) },
    });
    expect(
      screen.queryByLabelText(
        textMock('app_settings.setup_tab_switch_showFullNationalIdentityNumber'),
      ),
    ).not.toBeInTheDocument();
  });

  it('does not show the "showFullNationalIdentityNumber" switch when the app version cannot be read', async () => {
    const queryClient = createQueryClientMock();
    renderSetupTabInputFields({
      queries: { getAppVersion: () => Promise.reject(new Error('No app version')) },
      queryClient,
    });
    await waitFor(() =>
      expect(queryClient.getQueryState([QueryKey.AppVersion, org, app])?.status).toBe('error'),
    );
    expect(
      screen.queryByLabelText(
        textMock('app_settings.setup_tab_switch_showFullNationalIdentityNumber'),
      ),
    ).not.toBeInTheDocument();
  });

  it('loads the "showFullNationalIdentityNumber" value correctly', () => {
    renderSetupTabInputFields({
      appVersion: supportedAppVersion,
      componentProps: { appMetadata: { ...mockAppMetadata, showFullNationalIdentityNumber: true } },
    });
    expect(getShowFullNationalIdentityNumberSwitch()).toBeChecked();
  });

  it('saves "showFullNationalIdentityNumber" as true when the user turns the switch on', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields({ appVersion: supportedAppVersion });

    await user.click(getShowFullNationalIdentityNumberSwitch());

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      showFullNationalIdentityNumber: true,
    });
  });

  it('saves "showFullNationalIdentityNumber" as false when the user turns the switch off', async () => {
    const user = userEvent.setup();
    const appMetadata: ApplicationMetadata = {
      ...mockAppMetadata,
      showFullNationalIdentityNumber: true,
    };
    renderSetupTabInputFields({ appVersion: supportedAppVersion, componentProps: { appMetadata } });

    await user.click(getShowFullNationalIdentityNumberSwitch());

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    expect(updateAppMetadataMutation).toHaveBeenCalledWith({
      ...mockAppMetadata,
      showFullNationalIdentityNumber: false,
    });
  });

  it('does not add "showFullNationalIdentityNumber" when the user changes another switch', async () => {
    const user = userEvent.setup();
    renderSetupTabInputFields({ appVersion: supportedAppVersion });

    await user.click(
      screen.getByLabelText(textMock('app_settings.setup_tab_switch_autoDeleteOnProcessEnd')),
    );

    expect(updateAppMetadataMutation).toHaveBeenCalledTimes(1);
    const [savedMetadata] = updateAppMetadataMutation.mock.calls[0];
    expect(savedMetadata).not.toHaveProperty('showFullNationalIdentityNumber');
  });
});

const supportedAppVersion: AppVersion = { backendVersion: '9.0.0', frontendVersion: '9' };

const getShowFullNationalIdentityNumberSwitch = (): HTMLElement =>
  screen.getByLabelText(textMock('app_settings.setup_tab_switch_showFullNationalIdentityNumber'));

const defaultProps: SetupTabInputFieldsProps = {
  appMetadata: mockAppMetadata,
};

type Props = {
  componentProps?: Partial<SetupTabInputFieldsProps>;
  queries?: Partial<ServicesContextProps>;
  appVersion?: AppVersion;
  queryClient?: QueryClient;
};

const renderSetupTabInputFields = (props: Partial<Props> = {}) => {
  const { componentProps, queries, appVersion, queryClient = createQueryClientMock() } = props;
  if (appVersion) {
    queryClient.setQueryData([QueryKey.AppVersion, org, app], appVersion);
  }
  const allQueries = {
    ...queriesMock,
    ...queries,
  };
  return renderWithProviders(
    allQueries,
    queryClient,
  )(<SetupTabInputFields {...defaultProps} {...componentProps} />);
};
