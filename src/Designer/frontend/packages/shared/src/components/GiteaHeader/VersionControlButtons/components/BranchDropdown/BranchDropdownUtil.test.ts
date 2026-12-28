import { describe, expect, it } from 'vitest';
import { DEFAULT_APP_BRANCH } from 'app-shared/constants';
import { orderBranchNames } from './BranchDropdownUtil';

describe('orderBranchNames', () => {
  it('Should move master to the front without losing branches when master is in the middle', () => {
    const branchNames = ['feature-a', 'bugfix', DEFAULT_APP_BRANCH, 'feature-b'];

    expect(orderBranchNames(branchNames)).toEqual([
      DEFAULT_APP_BRANCH,
      'feature-a',
      'bugfix',
      'feature-b',
    ]);
  });

  it('Should return a list with only master when master is the only branch', () => {
    expect(orderBranchNames([DEFAULT_APP_BRANCH])).toEqual([DEFAULT_APP_BRANCH]);
  });

  it('Should return the full list when master is missing', () => {
    const branchNames = ['feature-a', 'bugfix', 'feature-b'];

    expect(orderBranchNames(branchNames)).toBe(branchNames);
  });
});
