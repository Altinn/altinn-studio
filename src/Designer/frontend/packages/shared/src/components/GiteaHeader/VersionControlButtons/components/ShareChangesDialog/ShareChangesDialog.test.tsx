import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import {
  VersionControlButtonsContext,
  type VersionControlButtonsContextProps,
} from '../../context';
import { mockVersionControlButtonsContextValue } from '../../test/mocks/versionControlContextMock';
import { renderWithProviders } from '../../../mocks/renderWithProviders';
import { ShareChangesDialog, type ShareChangesDialogProps } from './ShareChangesDialog';

const changedLayout: RepoStatus = {
  contentStatus: [{ filePath: 'App/ui/form/layouts/Side1.json', fileStatus: 'ModifiedInWorkdir' }],
  aheadBy: 0,
  behindBy: 0,
  hasMergeConflict: false,
  repositoryStatus: 'Ok',
};

const defaultProps: ShareChangesDialogProps = {
  open: true,
  isPreparing: false,
  onClose: vi.fn(),
};

describe('ShareChangesDialog', () => {
  it('shows the changed files in a dialog on top', async () => {
    const user = userEvent.setup();
    renderShareChangesDialog();

    expect(
      screen.getByRole('dialog', { name: textMock('sync_header.changes_to_share') }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(textMock('sync_header.describe_and_validate_sub_message')),
    ).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: textMock('sync_header.review_file_changes') }),
    );

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.show_changes_modal.title') }),
    ).toBeInTheDocument();
  });

  it('tells the user when there is nothing to share', () => {
    renderShareChangesDialog({}, { repoStatus: { ...changedLayout, contentStatus: [] } });

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.nothing_to_push') }),
    ).toBeInTheDocument();
  });

  it('shows the loading indicator until the header has the status', () => {
    renderShareChangesDialog({}, { repoStatus: undefined });

    expect(
      screen.getByRole('heading', { name: textMock('sync_header.controlling_service_status') }),
    ).toBeInTheDocument();
  });

  it('lets the user share only when the files are prepared', () => {
    renderShareChangesDialog({ isPreparing: true });

    expect(
      screen.getByLabelText(textMock('sync_header.describe_changes_made')),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') }),
    ).toBeDisabled();
  });

  it('shares the changes with the description and closes', async () => {
    const user = userEvent.setup();
    const commitAndPushChanges = vi.fn().mockResolvedValue(undefined);
    const onClose = vi.fn();
    renderShareChangesDialog({ onClose }, { commitAndPushChanges });

    await user.type(await findDescriptionField(), 'Felt for e-postadresse');
    await user.click(await findShareButton());

    expect(commitAndPushChanges).toHaveBeenCalledWith('Felt for e-postadresse');
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('closes when merge conflict mode becomes active', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const TestComponent = () => {
      const [hasMergeConflict, setHasMergeConflict] = useState(false);
      return (
        <VersionControlButtonsContext.Provider
          value={{ ...mockVersionControlButtonsContextValue, hasMergeConflict }}
        >
          <button onClick={() => setHasMergeConflict(true)}>Set conflict</button>
          <ShareChangesDialog {...defaultProps} onClose={onClose} />
        </VersionControlButtonsContext.Provider>
      );
    };
    renderWithProviders({}, createQueryClientMock())(<TestComponent />);

    await user.click(screen.getByRole('button', { name: 'Set conflict', hidden: true }));

    expect(onClose).toHaveBeenCalledTimes(1);
  });
});

const findDescriptionField = () =>
  screen.findByLabelText(textMock('sync_header.describe_changes_made'));

const findShareButton = () =>
  screen.findByRole('button', { name: textMock('sync_header.describe_and_validate_btnText') });

const renderShareChangesDialog = (
  props: Partial<ShareChangesDialogProps> = {},
  contextProps: Partial<VersionControlButtonsContextProps> = {},
) =>
  renderWithProviders(
    {},
    createQueryClientMock(),
  )(
    <VersionControlButtonsContext.Provider
      value={{
        ...mockVersionControlButtonsContextValue,
        repoStatus: changedLayout,
        ...contextProps,
      }}
    >
      <ShareChangesDialog {...defaultProps} {...props} />
    </VersionControlButtonsContext.Provider>,
  );
