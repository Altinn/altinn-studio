export enum MessageAuthor {
  User = 'User',
  Assistant = 'Assistant',
}

type Source = {
  title: string;
  url?: string;
  kind?: string;
};

export type ChatMessage = {
  id: string;
  threadId: string;
  createdAt: string;
  role: MessageAuthor;
  content: string;
  allowAppChanges?: boolean;
  attachmentFileNames?: string[];
  filesChanged?: string[];
  sources?: Source[];
  attachmentInstructionFlagged?: boolean;
  traceId?: string;
  feedbackThumbsUp?: boolean | null;
};

export type CreateChatMessagePayload = Omit<ChatMessage, 'id' | 'threadId' | 'createdAt'>;
