import js from '@eslint/js';
import tsPlugin from '@typescript-eslint/eslint-plugin';
import tsParser from '@typescript-eslint/parser';
import pluginImport from 'eslint-plugin-import';

export default [
  js.configs.recommended,
  {
    files: ['src/**/*.ts', 'e2e/**/*.ts'],
    languageOptions: {
      parser: tsParser,
      parserOptions: {
        ecmaVersion: 2023,
        sourceType: 'module',
      },
    },
    plugins: {
      '@typescript-eslint': tsPlugin,
      import: pluginImport,
    },
    rules: {
      ...tsPlugin.configs.recommended.rules,
      // Ensures this package declares everything it imports, instead of relying on what its consumers have installed.
      'import/no-extraneous-dependencies': [
        'error',
        { devDependencies: ['**/*.test.ts', 'e2e/**'] },
      ],
      // TypeScript checks that names exist.
      'no-undef': 'off',
    },
  },
  {
    // The core decides and does no I/O (docs/adr/0001). The adapters, the CLI and the reports depend on it, never the
    // other way round, so that it can be tested without a browser or a running app.
    files: ['src/domain/**/*.ts'],
    ignores: ['src/domain/**/*.test.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['**/adapters/**', '**/cli/**', '**/report/**'],
              message:
                'src/domain does no I/O and must not depend on the adapters, the CLI or the reports.',
            },
            {
              group: ['node:*', '@playwright/*', 'playwright', 'playwright/*'],
              message:
                'src/domain does no I/O. Take what it needs as data or as a function it is given.',
            },
          ],
        },
      ],
    },
  },
  {
    // The adapters run the core; the CLI chooses between them. The adapters must not depend on the CLI.
    files: ['src/adapters/**/*.ts', 'src/report/**/*.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['**/cli/**'],
              message: 'Only the CLI may depend on the CLI.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/**/*.ts'],
    rules: {
      'import/no-cycle': 'error',
    },
  },
];
