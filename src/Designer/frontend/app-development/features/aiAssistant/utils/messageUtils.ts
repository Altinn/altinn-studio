import type { AssistantMessage, AssistantMessageData, UserMessage } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import type { CreateChatMessagePayload } from 'app-shared/types/api';

export const WORKFLOW_ERROR_MESSAGE =
  'Beklager, noe gikk galt under behandlingen av forespørselen din. Prøv igjen, eller ta kontakt med oss.';

export function getAssistantMessageTimestamp(assistantMessage: AssistantMessageData): Date {
  return new Date(assistantMessage.timestamp || Date.now());
}

export function createWorkflowErrorMessage(content: string): AssistantMessage {
  return {
    role: MessageAuthor.Assistant,
    content,
    createdAt: new Date().toISOString(),
    filesChanged: [],
  };
}

export function toChatMessagePayload(
  message: UserMessage | AssistantMessage,
): CreateChatMessagePayload {
  const isUser = message.role === MessageAuthor.User;
  return {
    role: message.role,
    content: message.content,
    allowAppChanges: isUser ? message.allowAppChanges : undefined,
    attachmentFileNames: isUser
      ? message.attachments?.map((attachment) => attachment.name)
      : undefined,
    filesChanged: isUser ? undefined : message.filesChanged,
    sources: isUser ? undefined : message.sources,
    attachmentInstructionFlagged: isUser ? undefined : message.attachmentInstructionFlagged,
    traceId: isUser ? undefined : message.traceId,
  };
}
