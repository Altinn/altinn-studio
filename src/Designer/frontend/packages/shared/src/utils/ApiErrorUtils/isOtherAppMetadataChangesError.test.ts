import { describe, expect, it } from 'vitest';
import { isOtherAppMetadataChangesError } from './isOtherAppMetadataChangesError';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';

describe('isOtherAppMetadataChangesError', () => {
  it('is true for an error with the OtherAppMetadataChanges error code', () => {
    expect(isOtherAppMetadataChangesError(createApiErrorMock(409, 'OtherAppMetadataChanges'))).toBe(
      true,
    );
  });

  it('is false for other errors', () => {
    expect(isOtherAppMetadataChangesError(createApiErrorMock(409, 'GT_01'))).toBe(false);
    expect(isOtherAppMetadataChangesError(new Error('Push failed'))).toBe(false);
  });
});
