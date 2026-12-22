import { describe, expect, it } from 'vitest';
import {
  isMaskinportenDefaultScopesOptInVersion,
  isMaskinportenScopesSupportedVersion,
  isShowFullNationalIdentityNumberSupportedVersion,
  isVersionAtLeast,
} from './versionUtils';

describe('versionUtils', () => {
  describe('isVersionAtLeast', () => {
    it.each([
      ['9.0.0', 9, 0, 0, true],
      ['9', 9, 0, 0, true],
      ['9.0', 9, 0, 0, true],
      ['9.0.0-preview.1', 9, 0, 0, true],
      ['10.0.0', 9, 0, 0, true],
      ['9.1.0', 9, 0, 0, true],
      ['9.0.1', 9, 0, 0, true],
      ['8.3.0', 9, 0, 0, false],
      ['9.0.0', 9, 1, 0, false],
      ['9.1.0', 9, 1, 1, false],
      [undefined, 9, 0, 0, false],
      ['9.invalid.0', 9, 0, 0, false],
    ])(
      'returns %s when comparing %s against %s.%s.%s',
      (version, major, minor, patch, expected) => {
        expect(isVersionAtLeast(version, major, minor, patch)).toBe(expected);
      },
    );
  });

  describe('isMaskinportenDefaultScopesOptInVersion', () => {
    it.each([
      ['8.2.9', false],
      ['8.3.0', true],
      ['8.4.0', true],
      ['9.0.0-preview.1', false],
      ['9.0.0', false],
      [undefined, false],
    ])('returns %s for %s', (version, expected) => {
      expect(isMaskinportenDefaultScopesOptInVersion(version)).toBe(expected);
    });
  });

  describe('isMaskinportenScopesSupportedVersion', () => {
    it.each([
      ['8.2.9', false],
      ['8.3.0', true],
      ['9.0.0', true],
      [undefined, false],
    ])('returns %s for %s', (version, expected) => {
      expect(isMaskinportenScopesSupportedVersion(version)).toBe(expected);
    });
  });

  describe('isShowFullNationalIdentityNumberSupportedVersion', () => {
    it.each([
      [undefined, false],
      ['8.12.0', false],
      ['9.0.0-preview.9', false],
      ['9.0.0-preview.19', false],
      ['9.0.0-preview.20', true],
      ['9.0.0-preview.100', true],
      ['9.0.0-rc.1', true],
      ['9.0.0', true],
      ['10.0.0-preview.1', true],
    ])('for %s returns %s', (version, expected) => {
      expect(isShowFullNationalIdentityNumberSupportedVersion(version)).toBe(expected);
    });
  });
});
