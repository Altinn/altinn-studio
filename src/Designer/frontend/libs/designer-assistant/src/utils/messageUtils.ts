import type { AssistantMessage, UserAttachment, UserMessage } from '../types/ChatThread';
import { MessageAuthor } from '../types/MessageAuthor';

export { formatAssistantMessageContent } from './formatAssistantMessageContent';

export function createAssistantMessage(content: string): AssistantMessage {
  return {
    role: MessageAuthor.Assistant,
    content,
    createdAt: new Date().toISOString(),
  };
}

export function createUserMessage(
  content: string,
  allowAppChanges: boolean,
  attachments?: UserAttachment[],
): UserMessage {
  return {
    role: MessageAuthor.User,
    content,
    createdAt: new Date().toISOString(),
    allowAppChanges,
    attachments,
  };
}

export function filterCriticalFileNames(filePaths: string[]): string[] {
  const criticalFileNames = [
    'policy.xml',
    'applicationmetadata.json',
    '.csproj',
    'package.json',
    'dockerfile',
    '.dockerignore',
    'deployment/values.yaml',
    'directory.build.props',
    'nuget.config',
  ];
  return filePaths.filter((filePath) =>
    criticalFileNames.some((criticalFileName) => filePath.toLowerCase().endsWith(criticalFileName)),
  );
}

export function formatFileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function isUrlSafe(url: string): boolean {
  try {
    const parsed = new URL(url);
    return parsed.protocol === 'http:' || parsed.protocol === 'https:';
  } catch {
    return false;
  }
}
