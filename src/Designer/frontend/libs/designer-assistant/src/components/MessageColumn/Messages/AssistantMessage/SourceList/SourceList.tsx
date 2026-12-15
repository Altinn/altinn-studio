import type { ReactElement } from 'react';
import { StudioLink } from '@designer/components';
import { ExternalLinkIcon } from '@designer/icons';
import type { Source } from '../../../../../types/ChatThread';
import { ReferenceList } from '../ReferenceList';

export type SourceListProps = {
  sources: Source[];
  label: string;
};

export function SourceList({ sources, label }: SourceListProps): ReactElement {
  return (
    <ReferenceList label={label}>
      {sources.map((source, index) => (
        <li key={`${source.title}-${index}`}>
          <StudioLink
            href={source.url}
            target='_blank'
            rel='noopener noreferrer'
            icon={<ExternalLinkIcon />}
            iconPlacement='right'
          >
            {source.title}
          </StudioLink>
        </li>
      ))}
    </ReferenceList>
  );
}
