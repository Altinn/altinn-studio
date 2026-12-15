import { describe, expect, it } from 'vitest';
import { isAtLeastV9 } from 'app-shared/utils/appVersionUtils';

describe('isAtLeastV9', () => {
  it.each(['9.0.0', '9.0.0-rc.1', '10.0.0'])(
    'returns true for backend version %s',
    (backendVersion) => {
      expect(isAtLeastV9({ backendVersion, frontendVersion: backendVersion.split('.')[0] })).toBe(
        true,
      );
    },
  );

  it.each(['7.0.0', '8.9.0'])('returns false for backend version %s', (backendVersion) => {
    expect(isAtLeastV9({ backendVersion, frontendVersion: '4.0.0' })).toBe(false);
  });

  it('returns false when the version is unknown', () => {
    expect(isAtLeastV9(undefined)).toBe(false);
  });
});
