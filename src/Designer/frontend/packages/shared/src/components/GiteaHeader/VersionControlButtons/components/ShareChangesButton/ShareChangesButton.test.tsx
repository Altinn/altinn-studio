import { describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { ShareChangesButton } from './ShareChangesButton';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import {
  VersionControlButtonsContext,
  type VersionControlButtonsContextProps,
} from '../../context';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';
import { mockVersionControlButtonsContextValue } from '../../test/mocks/versionControlContextMock';
import { useMediaQuery } from '@designer/hooks';
import { renderWithProviders } from '../../../mocks/renderWithProviders';

vi.mock('@designer/hooks/src/hooks/useMediaQuery');

const changesToShare: RepoStatus = {
  contentStatus: [{ filePath: 'App/ui/form/layouts/Side1.json', fileStatus: 'ModifiedInWorkdir' }],
  aheadBy: 1,
  behindBy: 0,
  hasMergeConflict: false,
  repositoryStatus: 'Ok',
};

describe('ShareChangesButton', () => {
  it('opens the dialog with the changes to share', async () => {
    const user = userEvent.setup();
    renderShareChangesButton({
      queries: { getRepoStatus: vi.fn().mockResolvedValue(changesToShare) },
      versionControlButtonsContextProps: { hasPushRights: true, repoStatus: changesToShare },
    });

    await user.click(getShareButton());

    expect(
      await screen.findByRole('dialog', { name: textMock('sync_header.changes_to_share') }),
    ).toBeInTheDocument();
    expect(
      await screen.findByRole('button', { name: textMock('sync_header.review_file_changes') }),
    ).toBeInTheDocument();
  });

  it('closes the dialog with its close button', async () => {
    const user = userEvent.setup();
    renderShareChangesButton({
      queries: { getRepoStatus: vi.fn().mockResolvedValue(changesToShare) },
      versionControlButtonsContextProps: { hasPushRights: true },
    });

    await user.click(getShareButton());
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('prepares the files when it opens the dialog, and fetches the status after', async () => {
    const user = userEvent.setup();
    const calls: string[] = [];
    const onBeforeShare = vi.fn(async () => {
      calls.push('onBeforeShare');
    });
    const getRepoStatus = vi.fn(async () => {
      calls.push('getRepoStatus');
      return changesToShare;
    });
    renderShareChangesButton({
      queries: { getRepoStatus },
      versionControlButtonsContextProps: { hasPushRights: true, onBeforeShare },
    });

    await user.click(getShareButton());

    await waitFor(() => expect(calls).toEqual(['onBeforeShare', 'getRepoStatus']));
  });

  it('lets the user share when the files are prepared', async () => {
    const user = userEvent.setup();
    const preparation = Promise.withResolvers<void>();
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        hasPushRights: true,
        repoStatus: changesToShare,
        onBeforeShare: () => preparation.promise,
      },
    });

    await user.click(getShareButton());
    expect(getShareInDialogButton()).toBeDisabled();
    preparation.resolve();

    await waitFor(() => expect(getShareInDialogButton()).toBeEnabled());
  });

  it('lets the user share also when the preparation fails', async () => {
    const user = userEvent.setup();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        hasPushRights: true,
        repoStatus: changesToShare,
        onBeforeShare: () => Promise.reject(new Error('failed')),
      },
    });

    await user.click(getShareButton());

    await waitFor(() => expect(getShareInDialogButton()).toBeEnabled());
  });

  it('keeps preparing when the dialog opens again before the preparation is done', async () => {
    const user = userEvent.setup();
    const onBeforeShare = vi.fn(() => new Promise<void>(() => {}));
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        hasPushRights: true,
        repoStatus: changesToShare,
        onBeforeShare,
      },
    });

    await user.click(getShareButton());
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));
    await user.click(getShareButton());

    expect(onBeforeShare).toHaveBeenCalledTimes(1);
    expect(getShareInDialogButton()).toBeDisabled();
  });

  it('should render notificationIcon when there are no merge conflicts', () => {
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        repoStatus: {
          ...mockVersionControlButtonsContextValue.repoStatus,
          contentStatus: [{ filePath: '', fileStatus: '' }],
        },
      },
    });
    expect(screen.getByRole('status')).toBeInTheDocument();
  });

  it('should render notificationIcon when there are commits that were not pushed', () => {
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        repoStatus: { ...mockVersionControlButtonsContextValue.repoStatus, aheadBy: 1 },
      },
    });

    expect(screen.getByRole('status')).toBeInTheDocument();
  });

  it('should not render notificationIcon when there is nothing to share', () => {
    renderShareChangesButton();

    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('should render share changes button as disabled when there are merge conflicts', () => {
    renderShareChangesButton({
      versionControlButtonsContextProps: {
        repoStatus: {
          ...mockVersionControlButtonsContextValue.repoStatus,
          contentStatus: [{ filePath: '', fileStatus: '' }],
        },
        hasMergeConflict: true,
      },
    });

    expect(getShareButton()).toHaveAttribute('disabled');
  });

  it('should render share changes button as disabled when hasPushRight is false', () => {
    renderShareChangesButton({ versionControlButtonsContextProps: { hasPushRights: false } });

    expect(getShareButton()).toHaveAttribute('disabled');
  });

  it('should render the button with text on a large screen', () => {
    renderShareChangesButton();

    expect(getShareButton()).toHaveTextContent(textMock('sync_header.changes_to_share'));
  });

  it('should not render the button text on a small screen', () => {
    (useMediaQuery as Mock).mockReturnValue(true);
    renderShareChangesButton();

    expect(getShareButton()).not.toHaveTextContent(textMock('sync_header.changes_to_share'));
  });
});

const getShareButton = () =>
  screen.getByRole('button', { name: textMock('sync_header.changes_to_share') });

const getShareInDialogButton = () =>
  screen.getByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') });

type Props = {
  queries: Partial<ServicesContextProps>;
  versionControlButtonsContextProps: Partial<VersionControlButtonsContextProps>;
};

const renderShareChangesButton = (props: Partial<Props> = {}) => {
  const { queries, versionControlButtonsContextProps } = props;
  const contextValue = {
    ...mockVersionControlButtonsContextValue,
    ...versionControlButtonsContextProps,
  };
  // The header keeps its repo status in the cache.
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.RepoStatus, org, app], contextValue.repoStatus);

  return renderWithProviders(
    { ...queriesMock, ...queries },
    queryClient,
  )(
    <VersionControlButtonsContext.Provider value={contextValue}>
      <ShareChangesButton />
    </VersionControlButtonsContext.Provider>,
  );
};
