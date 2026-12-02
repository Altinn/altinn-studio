import { describe, expect, it, vi, beforeEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ComponentProps } from 'react';
import { MessageAuthor, type Assistant, type UserMessage } from '@designer/assistant';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { QueryKey } from 'app-shared/types/QueryKey';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { renderWithProviders } from 'app-development/test/mocks';
import { useAssistant, type UseAssistantResult } from '../hooks/useAssistant/useAssistant';
import { AssistantWorkspace } from './AssistantWorkspace';

vi.mock('../hooks/useAssistant/useAssistant');

// The composer of the real component needs a browser. This one sends one message, and shows the text it gets back.
vi.mock('@designer/assistant', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  Assistant: ({ onSubmitMessage, cancelledMessageContent }: ComponentProps<typeof Assistant>) => (
    <>
      <button onClick={() => onSubmitMessage(sentMessage)}>send</button>
      <output>{cancelledMessageContent}</output>
    </>
  ),
}));

let sentMessage: UserMessage;
const onSubmitMessage = vi.fn().mockResolvedValue(undefined);

const message = (allowAppChanges: boolean): UserMessage => ({
  role: MessageAuthor.User,
  content: 'Oversett tekstene til engelsk',
  createdAt: '2026-12-02T10:00:00Z',
  allowAppChanges,
});

const statusWithChanges = (changed: boolean): RepoStatus => ({
  aheadBy: 0,
  behindBy: 0,
  contentStatus: changed
    ? [{ filePath: 'App/config/texts/resource.nb.json', fileStatus: 'ModifiedInWorkdir' }]
    : [],
  hasMergeConflict: false,
  repositoryStatus: 'Ok',
});

describe('AssistantWorkspace', () => {
  beforeEach(() => {
    onSubmitMessage.mockClear();
    vi.mocked(useAssistant).mockReturnValue({
      connectionStatus: 'connected',
      workflowStatusByThread: {},
      chatThreads: [],
      messages: [],
      selectedThreadId: null,
      onSubmitMessage,
      cancelCurrentWorkflow: vi.fn(),
      respondToPermission: vi.fn(),
      cancelledMessageContent: null,
      clearCancelledMessageContent: vi.fn(),
      selectThread: vi.fn(),
      deleteThread: vi.fn(),
    } satisfies UseAssistantResult);
  });

  it.each([
    { allowAppChanges: true, changed: false },
    { allowAppChanges: false, changed: true },
    { allowAppChanges: false, changed: false },
  ])('sends the message right away when %o', async ({ allowAppChanges, changed }) => {
    const user = userEvent.setup();
    sentMessage = message(allowAppChanges);
    await renderWorkspace(statusWithChanges(changed));

    await user.click(screen.getByRole('button', { name: 'send' }));

    expect(onSubmitMessage).toHaveBeenCalledWith(sentMessage);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('asks first when the assistant may change an app with changes that are not shared', async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    await renderWorkspace(statusWithChanges(true));

    await user.click(screen.getByRole('button', { name: 'send' }));

    expect(onSubmitMessage).not.toHaveBeenCalled();
    expect(
      screen.getByRole('dialog', { name: textMock('ai_assistant.uncommitted_changes_heading') }),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: textMock('ai_assistant.uncommitted_changes_continue') }),
    );

    expect(onSubmitMessage).toHaveBeenCalledWith(sentMessage);
  });

  it('puts the text back in the composer when the user closes the dialog', async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    await renderWorkspace(statusWithChanges(true));

    await user.click(screen.getByRole('button', { name: 'send' }));
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));

    expect(onSubmitMessage).not.toHaveBeenCalled();
    expect(screen.getByRole('status')).toHaveTextContent(sentMessage.content);
  });
});

const renderWorkspace = async (repoStatus: RepoStatus) => {
  const queryClient = createQueryClientMock();
  const getRepoStatus = vi.fn().mockResolvedValue(repoStatus);
  renderWithProviders({ getRepoStatus }, queryClient, {}, `/${org}/${app}`)(<AssistantWorkspace />);
  await waitFor(() =>
    expect(queryClient.getQueryData([QueryKey.RepoStatus, org, app])).toEqual(repoStatus),
  );
};
