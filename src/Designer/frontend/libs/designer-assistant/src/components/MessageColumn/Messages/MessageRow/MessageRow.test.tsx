import { describe, expect, it } from 'vitest';
import { MessageRow, type MessageRowProps } from './MessageRow';
import { render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';

const label = 'Sender name';
const childText = 'Message body';

describe('MessageRow', () => {
  it('renders the sender label as a level 3 heading', () => {
    renderMessageRow();

    expect(screen.getByRole('heading', { level: 3, name: label })).toBeInTheDocument();
  });

  it('renders no heading when there is no sender label', () => {
    renderMessageRow({ label: '' });

    expect(screen.queryByRole('heading')).not.toBeInTheDocument();
  });

  it('renders the children', () => {
    renderMessageRow();

    expect(screen.getByText(childText)).toBeInTheDocument();
  });
});

const defaultProps: MessageRowProps = {
  label,
  variant: 'user',
  children: <span>{childText}</span>,
};

const renderMessageRow = (props: Partial<MessageRowProps> = {}): RenderResult =>
  render(<MessageRow {...defaultProps} {...props} />);
