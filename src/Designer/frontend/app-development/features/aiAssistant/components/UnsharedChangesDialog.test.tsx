import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { UnsharedChangesDialog } from './UnsharedChangesDialog';
import type { UnsharedChangesDialogProps } from './UnsharedChangesDialog';

describe('UnsharedChangesDialog', () => {
  it('goes on when the user chooses to continue', async () => {
    const user = userEvent.setup();
    const onContinue = vi.fn();
    renderUnsharedChangesDialog({ onContinue });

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
      renderUnsharedChangesDialog({ onClose });

      await user.click(screen.getByRole('button', { name: textMock(button) }));

      expect(onClose).toHaveBeenCalled();
    },
  );
});

const defaultProps: UnsharedChangesDialogProps = {
  open: true,
  onContinue: vi.fn(),
  onClose: vi.fn(),
};

function renderUnsharedChangesDialog(props: Partial<UnsharedChangesDialogProps> = {}) {
  return render(<UnsharedChangesDialog {...defaultProps} {...props} />);
}
