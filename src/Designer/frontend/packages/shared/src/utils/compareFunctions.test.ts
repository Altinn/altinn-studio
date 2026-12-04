import { describe, expect, test } from 'vitest';
import {
  alphabeticalCompareFunction,
  isBelowMinimumVersion,
  isBelowSupportedVersion,
} from 'app-shared/utils/compareFunctions';

describe('compareFunctions', () => {
  test('alphabeticalCompareFunction', () => {
    expect(alphabeticalCompareFunction('abc', 'bcd')).toBeLessThan(0);
    expect(alphabeticalCompareFunction('bcd', 'abc')).toBeGreaterThan(0);
    expect(alphabeticalCompareFunction('abc', 'abc')).toEqual(0);
  });

  describe('isBelowSupportedVersion', () => {
    test('returns true if version is invalid', () => {
      expect(isBelowSupportedVersion(null, 4)).toBeTruthy();
      expect(isBelowSupportedVersion('4', undefined)).toBeTruthy();
    });

    test('returns true if current version is less than the supported version', () => {
      expect(isBelowSupportedVersion('1.0.1', 2)).toBeTruthy();
      expect(isBelowSupportedVersion('2.1', 3)).toBeTruthy();
      expect(isBelowSupportedVersion('3', 4)).toBeTruthy();
    });
  });

  describe('isBelowMinimumVersion', () => {
    test.each([
      ['9.0.0-preview.16', '9.0.0-preview.17', true],
      ['9.0.0-preview.17', '9.0.0-preview.17', false],
      ['9.0.0-preview.100', '9.0.0-preview.17', false],
      ['9.0.0', '9.0.0-preview.17', false],
      ['9.0.0-preview.17', '9.0.0', true],
      ['9.1.0-preview.1', '9.0.0-preview.17', false],
      ['8.12.7', '9.0.0-preview.17', true],
      ['9.0.0-local.3', '9.0.0-preview.17', true],
      ['9.0.0-preview.17+abc123', '9.0.0-preview.17', false],
      ['10.0.0', '9.0.0-preview.17', false],
      ['8.5.6', '8.6.0', true],
      ['8.6.0', '8.6.0', false],
    ])('%s below %s is %s', (current, minimum, expected) => {
      expect(isBelowMinimumVersion(current, minimum)).toBe(expected);
    });

    test('returns true for a missing or unreadable version', () => {
      expect(isBelowMinimumVersion(undefined, '9.0.0')).toBe(true);
      expect(isBelowMinimumVersion('9', '9.0.0')).toBe(true);
      expect(isBelowMinimumVersion('', '9.0.0')).toBe(true);
    });
  });
});
