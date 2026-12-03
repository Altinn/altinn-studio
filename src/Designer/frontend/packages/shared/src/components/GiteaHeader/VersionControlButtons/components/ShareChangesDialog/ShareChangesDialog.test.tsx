import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';
import {
  VersionControlButtonsContext,
  type VersionControlButtonsContextProps,
} from '../../context';
import { mockVersionControlButtonsContextValue } from '../../test/mocks/versionControlContextMock';
import { renderWithProviders } from '../../../mocks/renderWithProviders';
import { ShareChangesDialog, type ShareChangesDialogProps } from './ShareChangesDialog';

const changedLayout: RepoStatus = {
  contentStatus: [{ filePath: 'App/ui/form/layouts/Side1.json', fileStatus: 'ModifiedInWorkdir' }],
  aheadBy: 0,
  behindBy: 0,
  hasMergeConflict: false,
  repositoryStatus: 'Ok',
};

const defaultProps: ShareChangesDialogProps = {
  open: true,
  onClose: vi.fn(),
};

describe('ShareChangesDialog', () => {
  it('shows the form to share in the first tab and the changed files in the second', async () => {
    const user = userEvent.setup();
    renderShareChangesDialog();

    expect(
      screen.getByRole('dialog', { name: textMock('sync_header.describe_and_validate') }),
    ).toBeInTheDocument();
    expect(await findShareTab()).toHaveAttribute('aria-selected', 'true');
    expect(await findDescriptionField()).toBeVisible();

    await user.click(
      screen.getByRole('tab', { name: textMock('sync_header.review_file_changes') }),
    );

    expect(
      screen.getByRole('columnheader', {
        name: textMock('sync_header.show_changes_modal.column_header_file_name'),
      }),
    ).toBeVisible();
    expect(screen.getByLabelText(textMock('sync_header.describe_changes_made'))).not.toBeVisible();
  });

  it('lets the page prepare the files before it lists the changes to share', async () => {
    const calls: string[] = [];
    const onBeforeShare = vi.fn(async () => {
      calls.push('onBeforeShare');
    });
    const getRepoStatus = vi.fn(async () => {
      calls.push('getRepoStatus');
      return changedLayout;
    });
    renderShareChangesDialog({}, { getRepoStatus }, { onBeforeShare });

    await waitFor(() => expect(calls).toEqual(['onBeforeShare', 'getRepoStatus']));
  });

  it('lists the changes to share also when the preparation fails', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const getRepoStatus = vi.fn().mockResolvedValue(changedLayout);
    const onBeforeShare = vi.fn(() => Promise.reject(new Error('failed')));
    renderShareChangesDialog({}, { getRepoStatus }, { onBeforeShare });

    await waitFor(() => expect(getRepoStatus).toHaveBeenCalled());
    expect(onBeforeShare).toHaveBeenCalledTimes(1);
  });

  it('tells the user when there is nothing to share', async () => {
    const getRepoStatus = vi.fn().mockResolvedValue({ ...changedLayout, contentStatus: [] });
    renderShareChangesDialog({}, { getRepoStatus });

    expect(
      await screen.findByRole('heading', { name: textMock('sync_header.nothing_to_push') }),
    ).toBeInTheDocument();
  });

  it('shows the loading indicator until the preparation has the status, also before the header has it', () => {
    const getRepoStatus = vi.fn(() => new Promise<RepoStatus>(() => {}));
    renderShareChangesDialog({}, { getRepoStatus }, { repoStatus: undefined });

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.controlling_service_status') }),
    ).toBeInTheDocument();
  });

  it('shares the changes with the description and closes', async () => {
    const user = userEvent.setup();
    const commitAndPushChanges = vi.fn().mockResolvedValue(undefined);
    const onClose = vi.fn();
    renderShareChangesDialog({ onClose }, {}, { commitAndPushChanges });

    await user.type(await findDescriptionField(), 'Felt for e-postadresse');
    await user.click(await findShareButton());

    expect(commitAndPushChanges).toHaveBeenCalledWith('Felt for e-postadresse');
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('closes when merge conflict mode becomes active', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const TestComponent = () => {
      const [hasMergeConflict, setHasMergeConflict] = useState(false);
      return (
        <VersionControlButtonsContext.Provider
          value={{ ...mockVersionControlButtonsContextValue, hasMergeConflict }}
        >
          <button onClick={() => setHasMergeConflict(true)}>Set conflict</button>
          <ShareChangesDialog open onClose={onClose} />
        </VersionControlButtonsContext.Provider>
      );
    };
    renderWithProviders({}, createQueryClientMock())(<TestComponent />);

    await user.click(screen.getByRole('button', { name: 'Set conflict', hidden: true }));

    expect(onClose).toHaveBeenCalledTimes(1);
  });
});

const findShareTab = () =>
  screen.findByRole('tab', { name: textMock('sync_header.share_changes_tab') });

const findDescriptionField = () =>
  screen.findByLabelText(textMock('sync_header.describe_changes_made'));

const findShareButton = () =>
  screen.findByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') });

const renderShareChangesDialog = (
  props: Partial<ShareChangesDialogProps> = {},
  queries: Partial<ServicesContextProps> = {},
  contextProps: Partial<VersionControlButtonsContextProps> = {},
) => {
  // The header and the assistant keep the repo status in the cache.
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.RepoStatus, org, app], changedLayout);
  return renderWithProviders(
    { getRepoStatus: vi.fn().mockResolvedValue(changedLayout), ...queries },
    queryClient,
  )(
    <VersionControlButtonsContext.Provider
      value={{
        ...mockVersionControlButtonsContextValue,
        repoStatus: changedLayout,
        ...contextProps,
      }}
    >
      <ShareChangesDialog {...defaultProps} {...props} />
    </VersionControlButtonsContext.Provider>,
  );
};
