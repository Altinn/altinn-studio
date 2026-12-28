import type { ReactElement } from 'react';
import type { TrailStep } from '../../../../types/WorkflowStatus';
import { MessageRow } from '../MessageRow';
import { ActivityTrail } from '../ActivityTrail';

export type AssistantLoadingBubbleProps = {
  steps: TrailStep[];
  assistantName: string;
};

export function AssistantLoadingBubble({
  steps,
  assistantName,
}: AssistantLoadingBubbleProps): ReactElement {
  return (
    <MessageRow label={assistantName} variant='assistant'>
      <ActivityTrail steps={steps} />
    </MessageRow>
  );
}
