import type { AssistantMessage, AssistantMessageData } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';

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
