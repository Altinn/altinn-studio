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

const nothingChanged: RepoStatus = { ...changedLayout, contentStatus: [] };

const defaultProps: ShareChangesDialogProps = {
  open: true,
  onClose: vi.fn(),
};

describe('ShareChangesDialog', () => {
  it('shows the changed files in a dialog on top', async () => {
    const user = userEvent.setup();
    renderShareChangesDialog();

    expect(
      screen.getByRole('dialog', { name: textMock('sync_header.changes_to_share') }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(textMock('sync_header.describe_and_validate_sub_message')),
    ).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: textMock('sync_header.review_file_changes') }),
    );

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.show_changes_modal.title') }),
    ).toBeInTheDocument();
  });

  it('fetches the status after the page has prepared the files', async () => {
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

  it('shares the changes also when the preparation fails', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const user = userEvent.setup();
    const commitAndPushChanges = vi.fn().mockResolvedValue(undefined);
    const onBeforeShare = vi.fn(() => Promise.reject(new Error('failed')));
    renderShareChangesDialog({}, {}, { commitAndPushChanges, onBeforeShare });

    await user.click(await findShareButton());

    await waitFor(() => expect(commitAndPushChanges).toHaveBeenCalledTimes(1));
  });

  it('lists the changes the header has while the page prepares the files', () => {
    const onBeforeShare = vi.fn(() => new Promise<void>(() => {}));
    renderShareChangesDialog({}, {}, { onBeforeShare });

    expect(
      screen.getByText(textMock('sync_header.describe_and_validate_sub_message')),
    ).toBeInTheDocument();
    expect(screen.getByLabelText(textMock('sync_header.describe_changes_made'))).toBeEnabled();
  });

  it('waits for the preparation before it tells the user that there is nothing to share', () => {
    const getRepoStatus = vi.fn(() => new Promise<RepoStatus>(() => {}));
    renderShareChangesDialog({}, { getRepoStatus }, { repoStatus: nothingChanged });

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.controlling_service_status') }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: textMock('sync_header.nothing_to_push') }),
    ).not.toBeInTheDocument();
  });

  it('shows the loading indicator until the preparation has the status, when the header does not have it', () => {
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

  it('shares the changes once the preparation is done, when the user shares before', async () => {
    const user = userEvent.setup();
    const commitAndPushChanges = vi.fn().mockResolvedValue(undefined);
    const preparation = Promise.withResolvers<void>();
    const onBeforeShare = vi.fn(() => preparation.promise);
    renderShareChangesDialog({}, {}, { commitAndPushChanges, onBeforeShare });

    await user.click(await findShareButton());

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.controlling_service_status') }),
    ).toBeInTheDocument();
    expect(commitAndPushChanges).not.toHaveBeenCalled();
    preparation.resolve();
    await waitFor(() => expect(commitAndPushChanges).toHaveBeenCalledTimes(1));
  });

  it('does not share when the preparation finds nothing to share', async () => {
    const user = userEvent.setup();
    const commitAndPushChanges = vi.fn().mockResolvedValue(undefined);
    const preparation = Promise.withResolvers<void>();
    const onBeforeShare = vi.fn(() => preparation.promise);
    const getRepoStatus = vi.fn().mockResolvedValue(nothingChanged);
    renderShareChangesDialog({}, { getRepoStatus }, { commitAndPushChanges, onBeforeShare });

    await user.click(await findShareButton());
    preparation.resolve();

    expect(
      await screen.findByRole('heading', { name: textMock('sync_header.nothing_to_push') }),
    ).toBeInTheDocument();
    expect(commitAndPushChanges).not.toHaveBeenCalled();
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

const findDescriptionField = () =>
  screen.findByLabelText(textMock('sync_header.describe_changes_made'));

const findShareButton = () =>
  screen.findByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') });

const renderShareChangesDialog = (
  props: Partial<ShareChangesDialogProps> = {},
  queries: Partial<ServicesContextProps> = {},
  contextProps: Partial<VersionControlButtonsContextProps> = {},
) => {
  const contextValue = {
    ...mockVersionControlButtonsContextValue,
    repoStatus: changedLayout,
    ...contextProps,
  };
  // The header keeps its repo status in the cache.
  const queryClient = createQueryClientMock();
  if (contextValue.repoStatus) {
    queryClient.setQueryData([QueryKey.RepoStatus, org, app], contextValue.repoStatus);
  }
  return renderWithProviders(
    { getRepoStatus: vi.fn().mockResolvedValue(changedLayout), ...queries },
    queryClient,
  )(
    <VersionControlButtonsContext.Provider value={contextValue}>
      <ShareChangesDialog {...defaultProps} {...props} />
    </VersionControlButtonsContext.Provider>,
  );
};
