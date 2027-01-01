import { describe, expect, it } from 'vitest';
import { isReleaseRefusedError } from './isReleaseRefusedError';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';

describe('isReleaseRefusedError', () => {
  it.each(['AppStatusMissing', 'AppStatusInvalid', 'AppSpecInvalid'])(
    'is true for a release refused with %s',
    (errorCode) => {
      expect(isReleaseRefusedError(createApiErrorMock(400, errorCode))).toBe(true);
    },
  );

  it('is false for other errors', () => {
    expect(isReleaseRefusedError(createApiErrorMock(409, 'GT_01'))).toBe(false);
    expect(isReleaseRefusedError(new Error('Build failed'))).toBe(false);
  });
});
