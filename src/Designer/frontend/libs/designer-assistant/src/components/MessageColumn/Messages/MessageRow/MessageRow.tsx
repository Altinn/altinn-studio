import type { ReactElement, ReactNode } from 'react';
import cn from 'classnames';
import { StudioHeading } from '@designer/components';
import classes from './MessageRow.module.css';

export type MessageRowProps = {
  label: string;
  variant: 'user' | 'assistant';
  children: ReactNode;
};

export function MessageRow({ label, variant, children }: MessageRowProps): ReactElement {
  return (
    <div className={cn(classes.row, classes[variant])}>
      <div className={classes.content}>
        {label && (
          <StudioHeading level={3} className='ds-sr-only'>
            {label}
          </StudioHeading>
        )}
        {children}
      </div>
    </div>
  );
}
