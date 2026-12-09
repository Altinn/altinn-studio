import js from '@eslint/js';
import tsPlugin from '@typescript-eslint/eslint-plugin';
import tsParser from '@typescript-eslint/parser';
import pluginImport from 'eslint-plugin-import';

export default [
  { ignores: ['dist/**'] },
  js.configs.recommended,
  {
    files: ['src/**/*.{ts,tsx}', 'vite.config.ts'],
    languageOptions: {
      parser: tsParser,
      parserOptions: {
        ecmaVersion: 2023,
        sourceType: 'module',
        ecmaFeatures: { jsx: true },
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
        { devDependencies: ['**/*.test.ts', 'vite.config.ts'] },
      ],
      // TypeScript checks that names exist.
      'no-undef': 'off',
    },
  },
  {
    // The domain core holds the rules of the lab and stays free of I/O, frameworks and the UI.
    files: ['src/domain/**/*.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            { group: ['node:*', 'react', 'react-dom', '@playwright/*', '@digdir/*'] },
            { group: ['../adapters/*', '../application/*', '../ui/*', '../cli/*'] },
          ],
        },
      ],
    },
  },
];
