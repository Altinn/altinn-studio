import { describe, expect, it } from 'vitest';
import { isAtLeastV9 } from './appLibVersion';

describe('isAtLeastV9', () => {
  it.each(['9.0.0.175', '10.1.0.0'])('returns true for %s', (version) => {
    expect(isAtLeastV9(version)).toBe(true);
  });

  it.each(['8.5.1.0', 'unknown'])('returns false for %s', (version) => {
    expect(isAtLeastV9(version)).toBe(false);
  });
});
