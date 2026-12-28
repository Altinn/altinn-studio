import { describe, expect, it } from 'vitest';
import { findNearestRemainingThreadId } from './threadUtils';

describe('threadUtils', () => {
  describe('findNearestRemainingThreadId', () => {
    const threadIds = ['a', 'b', 'c', 'd'];

    it('returns the next thread when it remains', () => {
      expect(findNearestRemainingThreadId(threadIds, ['a', 'c', 'd'], 'b')).toBe('c');
    });

    it('skips the threads after the removed thread that are also removed', () => {
      expect(findNearestRemainingThreadId(threadIds, ['a', 'd'], 'b')).toBe('d');
    });

    it('returns the nearest thread before the removed thread when no thread after it remains', () => {
      expect(findNearestRemainingThreadId(threadIds, ['a', 'b'], 'd')).toBe('b');
    });

    it('returns undefined when no thread remains', () => {
      expect(findNearestRemainingThreadId(['a'], [], 'a')).toBeUndefined();
    });

    it('returns undefined when the previous list does not contain the thread', () => {
      expect(findNearestRemainingThreadId(threadIds, threadIds, 'x')).toBeUndefined();
    });
  });
});
