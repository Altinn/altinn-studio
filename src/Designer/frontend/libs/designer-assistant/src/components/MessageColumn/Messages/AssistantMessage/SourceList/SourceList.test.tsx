import { describe, expect, it } from 'vitest';
import { SourceList, type SourceListProps } from './SourceList';
import { render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';
import type { Source } from '../../../../../types/ChatThread';

const sourcesLabel = 'Kilder';
const sourceTitle = 'Dynamiske uttrykk';
const safeUrl = 'https://docs.altinn.studio/nb/altinn-studio/reference/logic/expressions/';

const createSource = (overrides: Partial<Source> = {}): Source => ({
  title: sourceTitle,
  ...overrides,
});

describe('SourceList', () => {
  it('renders each source as a link that opens in a new tab', () => {
    renderSourceList({ sources: [createSource({ url: safeUrl, kind: 'docs' })] });

    expect(screen.getByRole('list', { name: sourcesLabel })).toBeInTheDocument();
    const link = screen.getByRole('link', { name: sourceTitle });
    expect(link).toHaveAttribute('href', safeUrl);
    expect(link).toHaveAttribute('target', '_blank');
  });

  it('renders a source without a URL as plain text', () => {
    renderSourceList({ sources: [createSource({ kind: 'skill', title: 'altinn-prefill' })] });

    expect(screen.getByRole('listitem')).toHaveTextContent('altinn-prefill');
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('renders a source with an unsafe URL as plain text', () => {
    renderSourceList({ sources: [createSource({ url: 'javascript:alert(1)' })] });

    expect(screen.getByRole('listitem')).toHaveTextContent(sourceTitle);
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('renders every source in the list', () => {
    renderSourceList({
      sources: [
        createSource({ title: 'Layout-skjema (Input)', url: safeUrl, kind: 'schema' }),
        createSource({ title: 'altinn-datamodels', kind: 'skill' }),
      ],
    });

    const items = screen.getAllByRole('listitem');
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent('Layout-skjema (Input)');
    expect(items[1]).toHaveTextContent('altinn-datamodels');
  });
});

const defaultProps: SourceListProps = {
  sources: [],
  label: sourcesLabel,
};

const renderSourceList = (props: Partial<SourceListProps> = {}): RenderResult =>
  render(<SourceList {...defaultProps} {...props} />);
