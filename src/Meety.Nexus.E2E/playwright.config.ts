import { defineConfig, devices } from '@playwright/test';

// Runs against a stack that is already up. ci/apphost-check.sh starts one and sets the variables.
export default defineConfig({
  testDir: './tests',
  timeout: 60_000,
  expect: { timeout: 15_000 },
  workers: 1,
  reporter: 'list',
  use: { trace: 'retain-on-failure' },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        permissions: ['camera', 'microphone'],
        launchOptions: {
          args: [
            '--use-fake-device-for-media-stream',
            '--use-fake-ui-for-media-stream',
            '--autoplay-policy=no-user-gesture-required',
          ],
        },
      },
    },
    // Only Chromium has simulated cameras and microphones, so the others do not enter a meeting.
    { name: 'firefox', testMatch: 'tabs.spec.ts', use: devices['Desktop Firefox'] },
    { name: 'webkit', testMatch: 'tabs.spec.ts', use: devices['Desktop Safari'] },
  ],
});
