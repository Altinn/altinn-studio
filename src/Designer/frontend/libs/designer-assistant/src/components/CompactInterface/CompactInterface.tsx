import type { Message } from '../../types/ChatThread';
import { MessageColumn } from '../MessageColumn/MessageColumn';
import classes from './CompactInterface.module.css';
import type { ReactElement } from 'react';
import { HeadingBar } from '../HeadingBar/HeadingBar';
import { createAssistantMessage } from '../../utils/messageUtils';
import type { AssistantProps } from '../../Assistant/Assistant';
import type { AssistantTexts } from '../../types/AssistantTexts';
import type { User } from '../../types/User';

export type CompactInterfaceProps = {
  texts: AssistantTexts;
  assistantDocsUrl: string;
  onSubmitMessage: AssistantProps['onSubmitMessage'];
  currentUser?: User;
};

/**
 * A one-column version of the chat interface without thread history, preview and code viewer.
 * Typical usage is as a pop-up assistant in the lower right corner of the browser window.
 */
export function CompactInterface({
  texts,
  assistantDocsUrl,
  onSubmitMessage,
  currentUser,
}: CompactInterfaceProps): ReactElement {
  const greetingMessage: Message = createAssistantMessage(texts.assistantFirstMessage);

  return (
    <div className={classes.compactInterface}>
      <HeadingBar texts={texts} />
      <MessageColumn
        texts={texts}
        assistantDocsUrl={assistantDocsUrl}
        messages={[greetingMessage]}
        onSubmitMessage={onSubmitMessage}
        enableCompactInterface={true}
        currentUser={currentUser}
      />
    </div>
  );
}
