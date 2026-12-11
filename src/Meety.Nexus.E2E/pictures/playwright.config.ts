import { defineConfig, devices } from '@playwright/test';
import tests from '../playwright.config';

const chromium = tests.projects?.find(({ name }) => name === 'chromium');

export default defineConfig({
  testDir: '.',
  reporter: 'line',
  expect: { timeout: 15_000 },
  use: { ...devices['Desktop Chrome'], ...chromium?.use },
});
