import { useId } from 'react';
import type { ReactElement, ReactNode } from 'react';
import { StudioHeading } from '@designer/components';
import classes from './ReferenceList.module.css';

export type ReferenceListProps = {
  label: string;
  children: ReactNode;
};

export function ReferenceList({ label, children }: ReferenceListProps): ReactElement {
  const labelId = useId();

  return (
    <div className={classes.referenceList}>
      <StudioHeading id={labelId} level={4} data-size='2xs'>
        {label}
      </StudioHeading>
      <ul role='list' aria-labelledby={labelId} className={classes.items}>
        {children}
      </ul>
    </div>
  );
}
