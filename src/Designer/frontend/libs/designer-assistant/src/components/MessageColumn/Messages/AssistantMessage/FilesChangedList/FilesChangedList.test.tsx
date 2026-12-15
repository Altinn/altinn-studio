import { describe, expect, it } from 'vitest';
import { FilesChangedList, type FilesChangedListProps } from './FilesChangedList';
import { render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';

const fileName = 'layout.json';
const directory = 'App/ui';
const filePath = `${directory}/${fileName}`;

const label = 'Changed files';

describe('FilesChangedList', () => {
  it('renders the label as a level 4 heading', () => {
    renderFilesChangedList();

    expect(screen.getByRole('heading', { level: 4, name: label })).toBeInTheDocument();
  });

  it('lists the full path of the file', () => {
    renderFilesChangedList();

    const list = screen.getByRole('list', { name: label });
    expect(list).toHaveTextContent(filePath);
  });

  it('does not render the files as buttons', () => {
    renderFilesChangedList();

    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('does not render a directory for a file path without one', () => {
    renderFilesChangedList({ filePaths: [fileName] });

    expect(screen.getByRole('listitem')).toHaveTextContent(new RegExp(`^${fileName}$`));
  });
});

const defaultProps: FilesChangedListProps = {
  filePaths: [filePath],
  label,
};

const renderFilesChangedList = (props: Partial<FilesChangedListProps> = {}): RenderResult =>
  render(<FilesChangedList {...defaultProps} {...props} />);
