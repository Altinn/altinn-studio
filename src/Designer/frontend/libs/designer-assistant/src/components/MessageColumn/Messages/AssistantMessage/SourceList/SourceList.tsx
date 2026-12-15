import type { ReactElement } from 'react';
import { StudioLink } from '@designer/components';
import { ExternalLinkIcon } from '@designer/icons';
import type { Source } from '../../../../../types/ChatThread';
import { isUrlSafe } from '../../../../../utils/messageUtils';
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
          <SourceItem source={source} />
        </li>
      ))}
    </ReferenceList>
  );
}

function SourceItem({ source }: { source: Source }): ReactElement {
  if (!source.url || !isUrlSafe(source.url)) return <>{source.title}</>;

  return (
    <StudioLink
      href={source.url}
      target='_blank'
      rel='noopener noreferrer'
      icon={<ExternalLinkIcon />}
      iconPlacement='right'
    >
      {source.title}
    </StudioLink>
  );
}
