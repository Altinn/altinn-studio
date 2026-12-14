import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { UnsharedChangesDialog } from './UnsharedChangesDialog';

describe('UnsharedChangesDialog', () => {
  it('goes on when the user chooses to continue', async () => {
    const user = userEvent.setup();
    const onContinue = vi.fn();
    render(<UnsharedChangesDialog open onContinue={onContinue} onClose={vi.fn()} />);

    await user.click(
      screen.getByRole('button', { name: textMock('ai_assistant.unshared_changes_continue') }),
    );

    expect(onContinue).toHaveBeenCalledTimes(1);
  });

  it.each(['general.close', 'general.cancel'])(
    'closes when the user chooses %s',
    async (button) => {
      const user = userEvent.setup();
      const onClose = vi.fn();
      render(<UnsharedChangesDialog open onContinue={vi.fn()} onClose={onClose} />);

      await user.click(screen.getByRole('button', { name: textMock(button) }));

      expect(onClose).toHaveBeenCalled();
    },
  );
});
