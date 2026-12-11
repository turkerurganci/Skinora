// T172i UI tour runs against the host stack on :8610.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: '.',
  testMatch: /.*\.tour\.ts/,
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 45 * 60 * 1000,
  expect: { timeout: 20_000 },
  reporter: 'list',
  use: {
    baseURL: process.env.E2E_BASE_URL || 'http://localhost:8610',
    trace: 'off',
    actionTimeout: 6000,
    navigationTimeout: 30000,
    launchOptions: {
      // Kurulu chromium sürümü Playwright'ın beklediğinden farklıysa yolu buradan verin.
      executablePath: process.env.TOUR_CHROMIUM || undefined,
    },
  },
});
