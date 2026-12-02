import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MessageAuthor, type UserMessage } from '@designer/assistant';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { repository } from 'app-shared/mocks/mocks';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { renderWithProviders } from 'app-development/test/mocks';
import {
  UncommittedChangesDialog,
  hasUncommittedChanges,
  type UncommittedChangesDialogProps,
} from './UncommittedChangesDialog';

const message: UserMessage = {
  role: MessageAuthor.User,
  content: 'Oversett tekstene til engelsk',
  createdAt: '2026-12-02T10:00:00Z',
  allowAppChanges: true,
};

const statusWith = (...files: RepoStatus['contentStatus']): RepoStatus => ({
  aheadBy: 0,
  behindBy: 0,
  contentStatus: files,
  hasMergeConflict: false,
  repositoryStatus: 'Ok',
});

const changedTexts = statusWith({
  filePath: 'App/config/texts/resource.nb.json',
  fileStatus: 'ModifiedInWorkdir',
});
const clean = statusWith();
const withPushRights = { ...repository, permissions: { admin: false, pull: true, push: true } };

describe('hasUncommittedChanges', () => {
  it('counts changed files, but not ignored ones', () => {
    expect(hasUncommittedChanges(changedTexts)).toBe(true);
    expect(
      hasUncommittedChanges(statusWith({ filePath: 'bin/a.dll', fileStatus: 'Ignored' })),
    ).toBe(false);
    expect(hasUncommittedChanges({ ...clean, aheadBy: 2 })).toBe(false);
  });
});

describe('UncommittedChangesDialog', () => {
  it('tells the user that the assistant works on top of their changes', () => {
    renderDialog();

    expect(
      screen.getByRole('dialog', { name: textMock('ai_assistant.uncommitted_changes_heading') }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('ai_assistant.uncommitted_changes_description')),
    ).toBeInTheDocument();
  });

  it('is closed when no message waits', () => {
    renderDialog({ message: null });

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('sends the message when the user continues without sharing', async () => {
    const user = userEvent.setup();
    const onSend = vi.fn();
    renderDialog({ onSend });

    await user.click(continueButton());

    expect(onSend).toHaveBeenCalledWith(message);
  });

  it('gives the message back when the user closes the dialog', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const onSend = vi.fn();
    renderDialog({ onClose, onSend });

    await user.click(screen.getByRole('button', { name: textMock('general.close') }));

    expect(onClose).toHaveBeenCalledWith(message);
    expect(onSend).not.toHaveBeenCalled();
  });

  it('offers to share first only to a user who can push', async () => {
    renderDialog({}, { getRepoMetadata: vi.fn().mockResolvedValue(repository) });

    await screen.findByRole('button', {
      name: textMock('ai_assistant.uncommitted_changes_continue'),
    });
    expect(shareFirstButton()).not.toBeInTheDocument();
  });

  it("shares the user's changes with Studio's form and then sends the message", async () => {
    const user = userEvent.setup();
    const onSend = vi.fn();
    const getRepoStatus = vi.fn().mockResolvedValue(changedTexts);
    const commitAndPushChanges = vi.fn().mockImplementation(async () => {
      getRepoStatus.mockResolvedValue(clean);
    });
    renderDialog({ onSend }, { getRepoStatus, commitAndPushChanges });

    await user.click(await findShareFirstButton());
    await user.type(
      await screen.findByLabelText(textMock('sync_header.describe_changes_made')),
      'Norske tekster',
    );
    await user.click(
      screen.getByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') }),
    );

    await waitFor(() => expect(onSend).toHaveBeenCalledWith(message));
    expect(commitAndPushChanges).toHaveBeenCalledWith(
      org,
      app,
      expect.objectContaining({ message: 'Norske tekster' }),
    );
  });

  it('keeps the message when the share fails', async () => {
    const user = userEvent.setup();
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const onSend = vi.fn();
    const getRepoStatus = vi.fn().mockResolvedValue(changedTexts);
    const commitAndPushChanges = vi.fn().mockRejectedValue(new Error('Gitea is down'));
    renderDialog({ onSend }, { getRepoStatus, commitAndPushChanges });

    await user.click(await findShareFirstButton());
    await user.click(
      await screen.findByRole('button', {
        name: textMock('sync_header.describe_and_validate_btnText'),
      }),
    );

    await waitFor(() => expect(commitAndPushChanges).toHaveBeenCalled());
    await waitFor(() => expect(getRepoStatus.mock.calls.length).toBeGreaterThan(2));
    expect(onSend).not.toHaveBeenCalled();
    consoleErrorSpy.mockRestore();
  });
});

const continueButton = () =>
  screen.getByRole('button', { name: textMock('ai_assistant.uncommitted_changes_continue') });

const shareFirstButton = () =>
  screen.queryByRole('button', { name: textMock('ai_assistant.uncommitted_changes_share_first') });

const findShareFirstButton = () =>
  screen.findByRole('button', { name: textMock('ai_assistant.uncommitted_changes_share_first') });

const renderDialog = (
  props: Partial<UncommittedChangesDialogProps> = {},
  queries: Partial<ServicesContextProps> = {},
) =>
  renderWithProviders(
    {
      getRepoMetadata: vi.fn().mockResolvedValue(withPushRights),
      getRepoStatus: vi.fn().mockResolvedValue(changedTexts),
      ...queries,
    },
    undefined,
    {},
    `/${org}/${app}`,
  )(<UncommittedChangesDialog message={message} onSend={vi.fn()} onClose={vi.fn()} {...props} />);
