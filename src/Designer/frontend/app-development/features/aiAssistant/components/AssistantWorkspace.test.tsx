import { describe, expect, it, vi, beforeEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ComponentProps } from 'react';
import { MessageAuthor, type Assistant, type UserMessage } from '@designer/assistant';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { repository } from 'app-shared/mocks/mocks';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import type { CreateRepoCommitPayload } from 'app-shared/types/api/CreateRepoCommitPayload';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { QueryKey } from 'app-shared/types/QueryKey';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { renderWithProviders } from 'app-development/test/mocks';
import {
  useAssistantWorkflow,
  type UseAssistantWorkflowResult,
} from '../hooks/useAssistantWorkflow/useAssistantWorkflow';
import { AssistantWorkspace } from './AssistantWorkspace';

vi.mock('../hooks/useAssistantWorkflow/useAssistantWorkflow');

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
    vi.mocked(useAssistantWorkflow).mockReturnValue({
      connectionStatus: 'connected',
      workflowStatusByThread: {},
      onSubmitMessage,
      cancelCurrentWorkflow: vi.fn(),
      respondToPermission: vi.fn(),
      cancelledMessageContent: null,
      clearCancelledMessageContent: vi.fn(),
    } satisfies UseAssistantWorkflowResult);
  });

  it.each([
    { allowAppChanges: true, changed: false },
    { allowAppChanges: false, changed: true },
    { allowAppChanges: false, changed: false },
  ])('sends the message right away when %o', async ({ allowAppChanges, changed }) => {
    const user = userEvent.setup();
    sentMessage = message(allowAppChanges);
    renderAssistantWorkspace(statusWithChanges(changed));

    await user.click(screen.getByRole('button', { name: 'send' }));

    expect(onSubmitMessage).toHaveBeenCalledWith(sentMessage);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('asks first when the assistant may change an app with changes that are not shared', async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    renderAssistantWorkspace(statusWithChanges(true));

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
    renderAssistantWorkspace(statusWithChanges(true));

    await user.click(screen.getByRole('button', { name: 'send' }));
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));

    expect(onSubmitMessage).not.toHaveBeenCalled();
    expect(screen.getByRole('status')).toHaveTextContent(sentMessage.content);
  });

  it("shares the user's changes and then sends the message", async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    let isShared = false;
    const commitAndPushChanges = vi.fn(async (_org, _app, payload: CreateRepoCommitPayload) => {
      isShared = true;
      return payload;
    });
    const getRepoStatus = vi.fn(async () => statusWithChanges(!isShared));
    renderAssistantWorkspace(statusWithChanges(true), { commitAndPushChanges, getRepoStatus });

    await user.click(screen.getByRole('button', { name: 'send' }));
    await user.click(
      screen.getByRole('button', { name: textMock('ai_assistant.uncommitted_changes_share') }),
    );
    await user.type(
      await screen.findByLabelText(textMock('sync_header.describe_changes_made')),
      'Norske tekster',
    );
    await user.click(
      screen.getByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') }),
    );

    await waitFor(() => expect(onSubmitMessage).toHaveBeenCalledWith(sentMessage));
    expect(commitAndPushChanges).toHaveBeenCalledWith(
      org,
      app,
      expect.objectContaining({ message: 'Norske tekster' }),
    );
  });

  it('puts the text back in the composer when the share fails', async () => {
    const user = userEvent.setup();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    sentMessage = message(true);
    const commitAndPushChanges = vi.fn().mockRejectedValue(new Error('Gitea is down'));
    renderAssistantWorkspace(statusWithChanges(true), { commitAndPushChanges });

    await user.click(screen.getByRole('button', { name: 'send' }));
    await user.click(
      screen.getByRole('button', { name: textMock('ai_assistant.uncommitted_changes_share') }),
    );
    await user.click(
      await screen.findByRole('button', {
        name: textMock('sync_header.describe_and_validate_btnText'),
      }),
    );

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(sentMessage.content));
    expect(onSubmitMessage).not.toHaveBeenCalled();
  });

  it('puts the text back in the composer when the user closes the share dialog', async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    renderAssistantWorkspace(statusWithChanges(true));

    await user.click(screen.getByRole('button', { name: 'send' }));
    await user.click(
      screen.getByRole('button', { name: textMock('ai_assistant.uncommitted_changes_share') }),
    );
    await screen.findByLabelText(textMock('sync_header.describe_changes_made'));
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(sentMessage.content));
    expect(onSubmitMessage).not.toHaveBeenCalled();
  });

  it('sends the message right away to a user who cannot share', async () => {
    const user = userEvent.setup();
    sentMessage = message(true);
    renderAssistantWorkspace(statusWithChanges(true), {}, false);

    await user.click(screen.getByRole('button', { name: 'send' }));

    expect(onSubmitMessage).toHaveBeenCalledWith(sentMessage);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

const renderAssistantWorkspace = (
  repoStatus: RepoStatus,
  queries: Partial<ServicesContextProps> = {},
  canPush = true,
) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.RepoStatus, org, app], repoStatus);
  queryClient.setQueryData([QueryKey.RepoMetadata, org, app], {
    ...repository,
    permissions: { ...repository.permissions, push: canPush },
  });
  renderWithProviders(
    { getRepoStatus: vi.fn().mockResolvedValue(repoStatus), ...queries },
    queryClient,
    {},
    `/${org}/${app}`,
  )(<AssistantWorkspace />);
};
