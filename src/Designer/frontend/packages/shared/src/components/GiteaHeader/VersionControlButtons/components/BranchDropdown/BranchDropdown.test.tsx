import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { screen } from '@testing-library/react';
import { BranchDropdown } from './BranchDropdown';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { renderWithProviders } from '../../../mocks/renderWithProviders';
import userEvent from '@testing-library/user-event';
import {
  branchesMock,
  currentBranchInfoMock,
  uncommittedChangesErrorMock,
} from '../../test/mocks/branchingMocks';
import { useBranchData } from '../../hooks/useBranchData/useBranchData';
import { useBranchOperations } from '../../hooks/useBranchOperations/useBranchOperations';
import { useMediaQuery } from '@designer/hooks';

vi.mock('../../hooks/useBranchData/useBranchData');
vi.mock('../../hooks/useBranchOperations/useBranchOperations');
vi.mock('@designer/hooks/src/hooks/useMediaQuery');

const mockUseBranchData = vi.mocked(useBranchData);
const mockUseBranchOperations = vi.mocked(useBranchOperations);

const checkoutExistingBranch = vi.fn();
const checkoutNewBranch = vi.fn();
const discardChangesAndCheckout = vi.fn();
const deleteCurrentBranch = vi.fn();
const clearUncommittedChangesError = vi.fn();

const mockBranchData = (overrides = {}) => {
  mockUseBranchData.mockReturnValue({
    currentBranch: currentBranchInfoMock.branchName,
    branchList: branchesMock,
    isLoading: false,
    ...overrides,
  });
};

const mockBranchOperations = (overrides = {}) => {
  mockUseBranchOperations.mockReturnValue({
    checkoutExistingBranch,
    checkoutNewBranch,
    discardChangesAndCheckout,
    deleteCurrentBranch,
    clearUncommittedChangesError,
    isLoading: false,
    uncommittedChangesError: null,
    createError: '',
    ...overrides,
  });
};

describe('BranchDropdown', () => {
  beforeEach(() => {
    mockBranchData();
    mockBranchOperations();
  });

  it('Should show loading spinner when loading branch data', () => {
    mockBranchData({ isLoading: true });

    renderBranchDropdown();
    const loadingSpinner = getLoadingSpinner();
    expect(loadingSpinner).toBeInTheDocument();
  });

  it('Should show loading spinner when performing branch operations', () => {
    mockBranchOperations({ isLoading: true });

    renderBranchDropdown();
    const loadingSpinner = getLoadingSpinner();
    expect(loadingSpinner).toBeInTheDocument();
  });

  it('Should render dropdown trigger with text on large screen', () => {
    renderBranchDropdown();

    const dropdownTrigger = getDropdownTrigger();
    expect(dropdownTrigger).toHaveTextContent(currentBranchInfoMock.branchName);
  });

  it('Should render dropdown trigger without text on small screen', () => {
    (useMediaQuery as Mock).mockReturnValue(true);
    renderBranchDropdown();

    const dropdownTrigger = getDropdownTrigger();
    expect(dropdownTrigger).not.toHaveTextContent(currentBranchInfoMock.branchName);
  });

  it('Should not render branch list when there is only one branch', async () => {
    const user = userEvent.setup();
    mockBranchData({ branchList: [branchesMock[0]] });
    renderBranchDropdown();

    await user.click(getDropdownTrigger());

    expect(queryBranchListHeading()).not.toBeInTheDocument();
  });

  it('Should render branch list and disable current branch', async () => {
    const user = userEvent.setup();
    renderBranchDropdown();
    const dropdownTrigger = getDropdownTrigger();
    await user.click(dropdownTrigger);

    const branchListHeading = queryBranchListHeading();
    const masterBranchButton = getMasterBranchButton();
    const featureBranchButton = getFeatureBranchButton();

    expect(branchListHeading).toBeInTheDocument();
    expect(masterBranchButton).toBeInTheDocument();
    expect(masterBranchButton).toBeDisabled();
    expect(featureBranchButton).toBeInTheDocument();
    expect(featureBranchButton).not.toBeDisabled();
  });

  it('Should list master first when it is not first in the branch list', async () => {
    const user = userEvent.setup();
    const [master, featureBranch] = branchesMock;
    mockBranchData({ branchList: [featureBranch, master] });
    renderBranchDropdown();
    await user.click(getDropdownTrigger());

    const branchButtons = screen.getAllByTitle(/branching\.switch_to_branch/);
    expect(branchButtons.map((button) => button.textContent)).toEqual(['master', 'feature-branch']);
  });

  it('Should call checkoutExistingBranch when clicking on a branch', async () => {
    const user = userEvent.setup();
    renderBranchDropdown();
    await user.click(getDropdownTrigger());
    await user.click(getFeatureBranchButton());

    expect(checkoutExistingBranch).toHaveBeenCalledWith('feature-branch');
  });

  it('Should open and close CreateBranchDialog', async () => {
    const user = userEvent.setup();
    renderBranchDropdown();
    const dropdownTrigger = getDropdownTrigger();
    await user.click(dropdownTrigger);

    const newBranchDialogTrigger = getNewBranchDialogTrigger();
    await user.click(newBranchDialogTrigger);

    const createBranchDialog = screen.getByRole('dialog');
    expect(createBranchDialog).toBeInTheDocument();

    const closeButton = screen.getByRole('button', { name: textMock('general.cancel') });
    await user.click(closeButton);

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('Should call checkoutNewBranch when creating a new branch', async () => {
    const user = userEvent.setup();
    renderBranchDropdown();
    const dropdownTrigger = getDropdownTrigger();
    await user.click(dropdownTrigger);

    const newBranchDialogTrigger = getNewBranchDialogTrigger();
    await user.click(newBranchDialogTrigger);

    const branchNameInput = screen.getByLabelText(
      textMock('branching.new_branch_dialog.branch_name_label'),
    );
    await user.type(branchNameInput, 'new-feature');

    const createButton = screen.getByRole('button', {
      name: textMock('branching.new_branch_dialog.create'),
    });
    await user.click(createButton);

    expect(checkoutNewBranch).toHaveBeenCalledWith('new-feature');
  });

  it('Should display UncommittedChangesDialog when uncommitted changes error exists', () => {
    mockBranchOperations({ uncommittedChangesError: uncommittedChangesErrorMock });
    renderBranchDropdown();

    const uncommittedChangesDialog = screen.getByRole('dialog');
    expect(uncommittedChangesDialog).toBeInTheDocument();
  });

  it('Should call discardChangesAndCheckout when clicking discard button', async () => {
    const user = userEvent.setup();
    mockBranchOperations({ uncommittedChangesError: uncommittedChangesErrorMock });
    vi.spyOn(window, 'confirm').mockReturnValue(true);

    renderBranchDropdown();

    const discardButton = screen.getByRole('button', {
      name: textMock('branching.uncommitted_changes_dialog.discard_and_switch'),
    });
    await user.click(discardButton);

    expect(discardChangesAndCheckout).toHaveBeenCalled();
  });

  it('Should call clearUncommittedChangesError when closing dialog', async () => {
    const user = userEvent.setup();
    mockBranchOperations({ uncommittedChangesError: uncommittedChangesErrorMock });

    renderBranchDropdown();

    const cancelButton = screen.getByRole('button', {
      name: textMock('branching.uncommitted_changes_dialog.cancel'),
    });
    await user.click(cancelButton);

    expect(clearUncommittedChangesError).toHaveBeenCalled();
  });

  it('Should show delete branch button when current branch is not master', async () => {
    const user = userEvent.setup();
    mockBranchData({ currentBranch: 'feature-branch' });
    renderBranchDropdown();
    await user.click(getDropdownTrigger());

    const deleteButton = getDeleteBranchButton();
    expect(deleteButton).toBeInTheDocument();
  });

  it('Should not show delete branch button when current branch is master', async () => {
    const user = userEvent.setup();
    renderBranchDropdown();
    await user.click(getDropdownTrigger());

    const deleteButton = queryDeleteBranchButton();
    expect(deleteButton).not.toBeInTheDocument();
  });

  it('Should open delete dialog when clicking delete branch button', async () => {
    const user = userEvent.setup();
    mockBranchData({ currentBranch: 'feature-branch' });
    renderBranchDropdown();
    await user.click(getDropdownTrigger());

    const deleteButton = getDeleteBranchButton();
    await user.click(deleteButton);

    const deleteDialog = screen.getByRole('dialog');
    expect(deleteDialog).toBeInTheDocument();
  });
});

const renderBranchDropdown = () => {
  return renderWithProviders()(<BranchDropdown />);
};

const getLoadingSpinner = () => {
  return screen.getByTestId('studio-spinner-test-id');
};

const getDropdownTrigger = () => {
  return screen.getByRole('button', { name: textMock('branching.select_branch') });
};

const getNewBranchDialogTrigger = () => {
  return screen.getByRole('button', { name: textMock('branching.new_branch_dialog.trigger') });
};

const getMasterBranchButton = () => {
  const masterButtons = screen.getAllByRole('button', { name: 'master' });
  const masterButtonInDropdown = masterButtons.at(-1);
  return masterButtonInDropdown;
};

const getFeatureBranchButton = () => {
  return screen.getByRole('button', { name: 'feature-branch' });
};

const getDeleteBranchButton = () => {
  return screen.getByRole('button', { name: textMock('branching.delete_branch_dialog.title') });
};

const queryDeleteBranchButton = () => {
  return screen.queryByRole('button', { name: textMock('branching.delete_branch_dialog.title') });
};

const queryBranchListHeading = () => {
  return screen.queryByText(textMock('branching.select_branch_heading'));
};
