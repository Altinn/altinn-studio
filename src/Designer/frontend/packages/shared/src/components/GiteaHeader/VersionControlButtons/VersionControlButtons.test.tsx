import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import { VersionControlButtons } from './VersionControlButtons';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { VersionControlButtonsContextProvider } from './context';
import {
  mockRepoStatus,
  mockVersionControlButtonsContextValue,
} from './test/mocks/versionControlContextMock';
import { renderWithProviders } from '../mocks/renderWithProviders';
import { GiteaHeaderContext } from '../context/GiteaHeaderContext';
import { repository } from 'app-shared/mocks/mocks';
import { org } from '@designer/testing/testids';

const mockOnPullSuccess = vi.fn();

describe('VersionControlButtons', () => {
  it('should render FetchChangesPopover and ShareChangesButton components', () => {
    renderVersionControlButtons();

    expect(
      screen.getByRole('button', { name: textMock('sync_header.fetch_changes') }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('sync_header.changes_to_share') }),
    ).toBeInTheDocument();
  });

  it('should disable ShareChangesButton if user has no push rights', () => {
    renderVersionControlButtons({
      getRepoMetadata: vi.fn().mockReturnValue({ data: { hasPushRights: false } }),
    });

    const shareChangesButton = screen.getByRole('button', {
      name: textMock('sync_header.changes_to_share'),
    });
    expect(shareChangesButton).toBeDisabled();
  });

  it('should disable FetchChangesPopover button if there are merge conflicts', () => {
    renderVersionControlButtons({
      getRepoStatus: vi.fn().mockReturnValue({ ...mockRepoStatus, hasMergeConflict: true }),
    });

    const fetchChangesButton = screen.getByRole('button', {
      name: textMock('sync_header.changes_to_share'),
    });
    expect(fetchChangesButton).toBeDisabled();
  });

  it('does not carry the description of the changes over to another repository', async () => {
    const user = userEvent.setup();
    renderVersionControlButtonsWithRepoSwitch();

    await openShareDialog(user);
    await user.type(await findDescriptionField(), 'Felt for e-postadresse');
    await user.click(screen.getByRole('button', { name: textMock('general.close') }));
    await user.click(screen.getByRole('button', { name: switchRepoButtonName }));
    await openShareDialog(user);

    expect(await findDescriptionField()).toHaveValue('');
  });
});

const switchRepoButtonName = 'Switch repository';

const getShareButton = () =>
  screen.getByRole('button', { name: textMock('sync_header.changes_to_share') });

const openShareDialog = async (user: UserEvent) => {
  await waitFor(() => expect(getShareButton()).toBeEnabled());
  await user.click(getShareButton());
};

const findDescriptionField = () =>
  screen.findByLabelText(textMock('sync_header.describe_changes_made'));

const VersionControlButtonsWithRepoSwitch = () => {
  const [repoName, setRepoName] = useState('first-repo');
  return (
    <GiteaHeaderContext.Provider value={{ owner: org, repoName }}>
      <button onClick={() => setRepoName('second-repo')}>{switchRepoButtonName}</button>
      <VersionControlButtons onPullSuccess={mockOnPullSuccess} />
    </GiteaHeaderContext.Provider>
  );
};

const renderVersionControlButtonsWithRepoSwitch = () =>
  renderWithProviders({
    ...queriesMock,
    getRepoMetadata: vi.fn().mockResolvedValue({
      ...repository,
      permissions: { ...repository.permissions, push: true },
    }),
    getRepoStatus: vi.fn().mockResolvedValue({
      ...mockRepoStatus,
      contentStatus: [{ filePath: 'App/ui/form/layouts/Side1.json', fileStatus: 'NewInWorkdir' }],
    }),
  })(<VersionControlButtonsWithRepoSwitch />);

const renderVersionControlButtons = (queries: Partial<ServicesContextProps> = {}) => {
  return renderWithProviders({ ...queriesMock, ...queries })(
    <VersionControlButtonsContextProvider {...mockVersionControlButtonsContextValue}>
      <VersionControlButtons onPullSuccess={mockOnPullSuccess} />
    </VersionControlButtonsContextProvider>,
  );
};
