import js from '@eslint/js';
import globals from 'globals';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import tseslint from 'typescript-eslint';

// The UI library only through its public entry and its style sheet, never its files.
const libraryEntry = {
  regex: '^@meety-labs/ui/(?!styles\\.css$)',
  message: 'Import from @meety-labs/ui only.',
};

const only = (part, forbidden) => ({
  files: [`src/${part}/**`],
  rules: {
    'no-restricted-imports': [
      'error',
      {
        patterns: [
          { group: forbidden, message: `src/${part} may not use this part.` },
          libraryEntry,
        ],
      },
    ],
  },
});

export default tseslint.config(
  { ignores: ['dist', 'coverage', 'package-build', 'package-out'] },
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

  {
    files: ['src/**'],
    rules: { 'no-restricted-imports': ['error', { patterns: [libraryEntry] }] },
  },

  // The four parts and what each may use (doc/architecture.md).
  only('protocol', ['../app*', '../platform*', '../ui*', 'react*', '@meety-labs/*']),
  only('app', ['../platform*', '../ui*', '../protocol/*', 'react*', '@meety-labs/*']),
  only('platform', ['../protocol*', '../ui*', '../app/*', 'react*', '@meety-labs/*']),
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
