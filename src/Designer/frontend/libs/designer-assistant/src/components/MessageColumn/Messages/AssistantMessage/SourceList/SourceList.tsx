import { useId } from 'react';
import type { ReactElement } from 'react';
import { StudioHeading, StudioLink } from '@designer/components';
import { ExternalLinkIcon } from '@designer/icons';
import type { Source } from '../../../../../types/ChatThread';
import { isUrlSafe } from '../../../../../utils/messageUtils';
import classes from './SourceList.module.css';

export type SourceListProps = {
  sources: Source[];
  label: string;
};

export function SourceList({ sources, label }: SourceListProps): ReactElement {
  const labelId = useId();

  return (
    <div className={classes.sourceList}>
      <StudioHeading id={labelId} level={4} data-size='2xs' className={classes.label}>
        {label}
      </StudioHeading>
      <ul role='list' aria-labelledby={labelId} className={classes.chips}>
        {sources.map((source, index) => (
          <li key={`${source.title}-${index}`}>
            <SourceItem source={source} />
          </li>
        ))}
      </ul>
    </div>
  );
}

function SourceItem({ source }: { source: Source }): ReactElement {
  if (!source.url || !isUrlSafe(source.url)) {
    return <span className={classes.chip}>{source.title}</span>;
  }

  return (
    <StudioLink
      href={source.url}
      target='_blank'
      rel='noopener noreferrer'
      className={classes.chip}
      icon={<ExternalLinkIcon />}
      iconPlacement='right'
    >
      {source.title}
    </StudioLink>
  );
}
