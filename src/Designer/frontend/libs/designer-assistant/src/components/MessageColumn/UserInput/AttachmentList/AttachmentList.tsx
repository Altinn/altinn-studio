import type { ReactElement } from 'react';
import { StudioChip } from '@designer/components';
import type { UserAttachment } from '../../../../types/ChatThread';
import classes from './AttachmentList.module.css';

export type AttachmentListProps = {
  attachments: UserAttachment[];
  onRemove: (index: number) => void;
};

export function AttachmentList({ attachments, onRemove }: AttachmentListProps): ReactElement {
  return (
    <ul className={classes.attachmentList}>
      {attachments.map((attachment, index) => (
        <li key={`${attachment.name}-${attachment.size}-${index}`}>
          <StudioChip.Removable className={classes.attachmentChip} onClick={() => onRemove(index)}>
            {attachment.name}
          </StudioChip.Removable>
        </li>
      ))}
    </ul>
  );
}
