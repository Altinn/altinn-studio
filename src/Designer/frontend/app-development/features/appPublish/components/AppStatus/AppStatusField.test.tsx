import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { renderWithProviders } from '../../../../test/testUtils';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { APP_DEVELOPMENT_BASENAME } from 'app-shared/constants';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import type { BuildAppStatus } from 'app-shared/types/AppStatus';
import { AppStatusField } from './AppStatusField';

const appMetadataFilePath = 'App/config/applicationmetadata.json';

const renderAppStatusField = (
  status: BuildAppStatus | undefined,
  queries: Partial<ServicesContextProps> = {},
) =>
  renderWithProviders(<AppStatusField status={status} isLoading={false} />, {
    queries,
    queryClient: createQueryClientMock(),
    startUrl: `${APP_DEVELOPMENT_BASENAME}/${org}/${app}/deploy`,
  });

const statusRadio = (key: string) => screen.getByRole('radio', { name: textMock(key) });
const button = (key: string) => screen.getByRole('button', { name: textMock(key) });

describe('AppStatusField', () => {
  it('opens a dialog with the committed status selected', async () => {
    const user = userEvent.setup();
    renderAppStatusField('Completed');

    await user.click(button('app_create_release.app_status_legend'));

    expect(statusRadio('app_create_release.app_status_completed')).toBeChecked();
    expect(statusRadio('app_create_release.app_status_under_development')).not.toBeChecked();
  });

  it('saves the selected status and closes the dialog', async () => {
    const user = userEvent.setup();
    const updateAppStatus = vi.fn().mockResolvedValue({ status: 'Completed' });
    renderAppStatusField('UnderDevelopment', { updateAppStatus });

    await user.click(button('app_create_release.app_status_legend'));
    await user.click(statusRadio('app_create_release.app_status_completed'));
    await user.click(button('app_create_release.app_status_save'));

    expect(updateAppStatus).toHaveBeenCalledWith(org, app, { status: 'Completed' });
    await waitFor(() => expect(screen.queryByRole('radio')).not.toBeInTheDocument());
  });

  it('cannot save until a status is chosen when the app has none', async () => {
    const user = userEvent.setup();
    renderAppStatusField(undefined);

    await user.click(button('app_create_release.app_status_legend'));

    expect(button('app_create_release.app_status_save')).toBeDisabled();
    await user.click(statusRadio('app_create_release.app_status_under_development'));
    expect(button('app_create_release.app_status_save')).toBeEnabled();
  });

  it('cannot save the status the app already has', async () => {
    const user = userEvent.setup();
    renderAppStatusField('Completed');

    await user.click(button('app_create_release.app_status_legend'));

    expect(button('app_create_release.app_status_save')).toBeDisabled();
    await user.click(statusRadio('app_create_release.app_status_under_development'));
    expect(button('app_create_release.app_status_save')).toBeEnabled();
    await user.click(statusRadio('app_create_release.app_status_completed'));
    expect(button('app_create_release.app_status_save')).toBeDisabled();
  });

  it('does not save when the dialog is cancelled', async () => {
    const user = userEvent.setup();
    const updateAppStatus = vi.fn();
    renderAppStatusField('UnderDevelopment', { updateAppStatus });

    await user.click(button('app_create_release.app_status_legend'));
    await user.click(statusRadio('app_create_release.app_status_completed'));
    await user.click(button('general.cancel'));

    expect(updateAppStatus).not.toHaveBeenCalled();
    expect(screen.queryByRole('radio')).not.toBeInTheDocument();
  });

  it.each([
    ['app_create_release.app_status_include_other_changes', 'Include'],
    ['app_create_release.app_status_discard_other_changes', 'Discard'],
  ])(
    'shows the other changes to the file, and saves again with %s',
    async (buttonKey, otherChanges) => {
      const user = userEvent.setup();
      const updateAppStatus = vi
        .fn()
        .mockRejectedValueOnce(createApiErrorMock(409, 'OtherAppMetadataChanges'))
        .mockResolvedValue({ status: 'Completed' });
      const getRepoDiff = vi.fn().mockResolvedValue({
        [appMetadataFilePath]:
          '@@ -1,3 +1,4 @@\n {\n+  "copyInstanceSettings": {},\n   "id": "ttd/app"\n }',
      });
      renderAppStatusField('UnderDevelopment', { updateAppStatus, getRepoDiff });

      await user.click(button('app_create_release.app_status_legend'));
      await user.click(statusRadio('app_create_release.app_status_completed'));
      await user.click(button('app_create_release.app_status_save'));

      expect(
        await screen.findByText(textMock('app_create_release.app_status_other_changes_heading')),
      ).toBeInTheDocument();
      expect(
        screen.getByText(textMock('app_create_release.app_status_change_summary')),
      ).toBeInTheDocument();
      expect(
        await screen.findByTitle(
          textMock('sync_header.show_changes_modal.file_diff_title', {
            fileName: 'applicationmetadata.json',
          }),
        ),
      ).toBeInTheDocument();

      await user.click(button(buttonKey));

      expect(updateAppStatus).toHaveBeenLastCalledWith(org, app, {
        status: 'Completed',
        otherChanges,
      });
      await waitFor(() =>
        expect(
          screen.queryByText(textMock('app_create_release.app_status_other_changes_heading')),
        ).not.toBeInTheDocument(),
      );
    },
  );

  it('does not offer the choices until the changes to the file can be shown', async () => {
    const user = userEvent.setup();
    const updateAppStatus = vi
      .fn()
      .mockRejectedValueOnce(createApiErrorMock(409, 'OtherAppMetadataChanges'));
    const getRepoDiff = vi
      .fn()
      .mockRejectedValueOnce(createApiErrorMock(500))
      .mockResolvedValue({ [appMetadataFilePath]: '@@ -1 +1 @@\n-{}\n+{ }' });
    renderAppStatusField('UnderDevelopment', { updateAppStatus, getRepoDiff });

    await user.click(button('app_create_release.app_status_legend'));
    await user.click(statusRadio('app_create_release.app_status_completed'));
    await user.click(button('app_create_release.app_status_save'));

    expect(
      await screen.findByText(textMock('sync_header.show_changes_modal.repo_diff_error_title')),
    ).toBeInTheDocument();
    expect(button('app_create_release.app_status_include_other_changes')).toBeDisabled();
    expect(button('app_create_release.app_status_discard_other_changes')).toBeDisabled();

    await user.click(button('general.try_again'));

    await waitFor(() =>
      expect(button('app_create_release.app_status_include_other_changes')).toBeEnabled(),
    );
    expect(button('app_create_release.app_status_discard_other_changes')).toBeEnabled();
  });

  it('says which status is set when the app had none', async () => {
    const user = userEvent.setup();
    const updateAppStatus = vi
      .fn()
      .mockRejectedValueOnce(createApiErrorMock(409, 'OtherAppMetadataChanges'));
    renderAppStatusField(undefined, { updateAppStatus });

    await user.click(button('app_create_release.app_status_legend'));
    await user.click(statusRadio('app_create_release.app_status_completed'));
    await user.click(button('app_create_release.app_status_save'));

    expect(
      await screen.findByText(textMock('app_create_release.app_status_set_summary')),
    ).toBeInTheDocument();
  });
});
