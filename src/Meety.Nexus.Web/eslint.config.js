import js from '@eslint/js';
import globals from 'globals';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import tseslint from 'typescript-eslint';

const only = (part, forbidden) => ({
  files: [`src/${part}/**`],
  rules: {
    'no-restricted-imports': [
      'error',
      { patterns: [{ group: forbidden, message: `src/${part} may not use this part.` }] },
    ],
  },
});

export default tseslint.config(
  { ignores: ['dist', 'coverage'] },
  {
    files: ['**/*.{ts,tsx}'],
    extends: [js.configs.recommended, ...tseslint.configs.strict],
    languageOptions: {
      ecmaVersion: 2022,
      globals: globals.browser,
    },
    plugins: {
      'react-hooks': reactHooks,
      'react-refresh': reactRefresh,
    },
    rules: {
      ...reactHooks.configs.recommended.rules,
      'react-refresh/only-export-components': ['warn', { allowConstantExport: true }],
    },
  },

  // The four parts and what each may use (doc/architecture.md).
  only('protocol', ['../app*', '../platform*', '../ui*', 'react*']),
  only('app', ['../platform*', '../ui*', '../protocol/*', 'react*']),
  only('platform', ['../protocol*', '../ui*', '../app/*', 'react*']),
  only('ui', ['../protocol*', '../platform*', '../app/*']),
  {
    files: ['src/protocol/**', 'src/app/**'],
    ignores: ['**/*.test.ts'],
    rules: {
      'no-restricted-globals': [
        'error',
        ...['window', 'document', 'navigator', 'location', 'localStorage', 'sessionStorage'].map(
          (name) => ({ name, message: 'The page belongs to platform and ui.' }),
        ),
      ],
    },
  },
);
