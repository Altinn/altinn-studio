import { describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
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

const description = 'Felt for e-postadresse';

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
    await closeDialog(user);

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('keeps the description when the user closes the dialog and opens it again', async () => {
    const user = userEvent.setup();
    renderShareChangesButtonWithChanges();

    await user.click(getShareButton());
    await user.type(await findDescriptionField(), description);
    await closeDialog(user);
    await user.click(getShareButton());

    expect(await findDescriptionField()).toHaveValue(description);
  });

  it('clears the description when the changes are shared', async () => {
    const user = userEvent.setup();
    renderShareChangesButtonWithChanges({ commitAndPushChanges: vi.fn().mockResolvedValue(true) });

    await user.click(getShareButton());
    await user.type(await findDescriptionField(), description);
    await user.click(getConfirmShareButton());
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(getShareButton());

    expect(await findDescriptionField()).toHaveValue('');
  });

  it('keeps the description when the share fails', async () => {
    const user = userEvent.setup();
    renderShareChangesButtonWithChanges({ commitAndPushChanges: vi.fn().mockResolvedValue(false) });

    await user.click(getShareButton());
    await user.type(await findDescriptionField(), description);
    await user.click(getConfirmShareButton());
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(getShareButton());

    expect(await findDescriptionField()).toHaveValue(description);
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

const getConfirmShareButton = () =>
  screen.getByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') });

const findDescriptionField = () =>
  screen.findByLabelText(textMock('sync_header.describe_changes_made'));

const closeDialog = (user: UserEvent) =>
  user.click(screen.getByRole('button', { name: textMock('general.close') }));

type Props = {
  queries: Partial<ServicesContextProps>;
  versionControlButtonsContextProps: Partial<VersionControlButtonsContextProps>;
};

const renderShareChangesButtonWithChanges = (
  contextProps: Partial<VersionControlButtonsContextProps> = {},
) =>
  renderShareChangesButton({
    queries: { getRepoStatus: vi.fn().mockResolvedValue(changesToShare) },
    versionControlButtonsContextProps: { hasPushRights: true, ...contextProps },
  });

const renderShareChangesButton = (props: Partial<Props> = {}) => {
  const { queries, versionControlButtonsContextProps } = props;

  return renderWithProviders(
    { ...queriesMock, ...queries },
    createQueryClientMock(),
  )(
    <VersionControlButtonsContext.Provider
      value={{ ...mockVersionControlButtonsContextValue, ...versionControlButtonsContextProps }}
    >
      <ShareChangesButton />
    </VersionControlButtonsContext.Provider>,
  );
};
