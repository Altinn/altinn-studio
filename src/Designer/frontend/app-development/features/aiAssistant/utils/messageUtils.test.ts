import { describe, expect, it } from 'vitest';
import type { AssistantMessageData } from '@designer/assistant';
import { getAssistantMessageTimestamp } from './messageUtils';

// Test data
const testTimestamp = 1_700_000_000_000;
const baseAssistantMessage: AssistantMessageData = {
  response: 'Hello',
  timestamp: testTimestamp,
};

describe('messageUtils', () => {
  describe('getAssistantMessageTimestamp', () => {
    it('uses assistant timestamp', () => {
      expect(getAssistantMessageTimestamp(baseAssistantMessage)).toEqual(new Date(testTimestamp));
    });
  });
});
