import { describe, expect, it } from 'vitest';

import { patternExample } from './pattern-example.ts';

describe('patternExample', () => {
  it('makes a string that matches patterns from production data models', () => {
    expect(patternExample('^NO\\.FCL\\.[0-9]{6}(-[0-9]{5})?$')).toBe('NO.FCL.000000');
    expect(patternExample('^.{16}$')).toBe('a'.repeat(16));
    expect(patternExample('^[A-Z]{2}\\d{4}$')).toBe('AA1111');
    expect(patternExample('^(ja|nei)$')).toBe('ja');
    expect(patternExample('^[^@\\s]+@[^@\\s]+\\.[a-z]{2,}$')).toBe('a@a.aa');
    expect(patternExample('^((00)?|(\\+)?)\\d{8,}$')).toBe('11111111');
  });

  it('has no example for what it does not read', () => {
    expect(patternExample('^(?=.*\\d).+$')).toBeUndefined();
    expect(patternExample('^(a)\\1$')).toBeUndefined();
    expect(patternExample(undefined)).toBeUndefined();
  });
});
