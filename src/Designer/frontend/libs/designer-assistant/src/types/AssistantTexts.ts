export type AssistantTexts = {
  heading: string;
  preview: string;
  fileBrowser: string;
  toolColumnMode: string;
  hideThreads: string;
  hideThreadsShort: string;
  showThreads: string;
  newThread: string;
  previousThreads: string;
  threadSelector: ThreadSelectorTexts;
  emptyThread: EmptyThreadTexts;
  textarea: TextAreaTexts;
  addAttachment: string;
  attachmentsTooLarge: string;
  connectionLost: string;
  privacyNotice: string;
  privacyNoticeLink: string;
  allowAppChangesSwitch: string;
  send: string;
  cancel: string;
  assistantFirstMessage: string;
  feedback: MessageFeedbackTexts;
  criticalFileAlert: CriticalFileAlertTexts;
  securityNoticeAlert: SecurityNoticeAlertTexts;
  permissionPrompt: PermissionPromptTexts;
  sourcesLabel: string;
  messagePosition: (position: number, total: number) => string;
};

export type ThreadSelectorTexts = {
  deleteThread: string;
  deleteThreadConfirm: string;
};

export type PermissionPromptTexts = {
  heading: string;
  allow: string;
  deny: string;
};

export type CriticalFileAlertTexts = {
  heading: string;
  description: string;
};

export type SecurityNoticeAlertTexts = {
  heading: string;
  description: string;
};

export type MessageFeedbackTexts = {
  thumbsUp: string;
  thumbsDown: string;
  heading: string;
  detailsLabel: string;
  detailsOptionalTag: string;
  submit: string;
  clear: string;
  cancel: string;
};

export type EmptyThreadTexts = {
  welcome: string;
  instruction: string;
};

export type TextAreaTexts = {
  placeholder: string;
};
