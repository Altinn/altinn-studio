import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    include: ['src/**/*.test.ts'],
    // The expression tests format dates in UTC, as app-frontend's own run of them does.
    env: { TZ: 'UTC' },
  },
});
