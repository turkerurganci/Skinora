import { defineConfig, devices } from '@playwright/test';
import { e2eConfig } from './src/config';

/**
 * Single worker — the specs own shared DB state and drive a global sequence. The
 * API suites use plain fetch (no browser); the UI smoke uses the chromium project.
 *
 * T138 raised the per-test timeout from 12 to 20 minutes, and the reason is a
 * business rule rather than slow infrastructure. 02 §4.5.1 puts a settlement
 * window between ITEM_DELIVERED and COMPLETED, and `payout_settlement_days`
 * floors at 7 days — unshortenable by any setting (SystemSettingsValidator). A
 * test that wants to see COMPLETED therefore brings the eligibility clock forward
 * (DEPLOY_RUNBOOK §G.4 control 10a) and then waits out the REAL jobs behind it:
 * settlement-verification (then on a five-minute cron), then the payout queue,
 * dispatch and confirmation jobs on per-minute ones. Worst case that was ~8
 * minutes on top of the flow itself, which did not fit inside 12.
 *
 * T172g raised it again, 20 to 30 minutes. The settlement is a trace
 * settlement: the item must be seen twice in the buyer's unprotected context,
 * and on the five-minute cron of the time one verdict cost up to ~10 minutes.
 * T172r reads a due row every 20 seconds, so a verdict now costs ~1.5 minutes
 * (the gap between sightings is shortened to 1 minute by seedHappyPath). The
 * ceiling is left as it is: it bounds a failure, it does not slow a pass.
 */
export default defineConfig({
  testDir: './tests',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 30 * 60 * 1000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: e2eConfig.baseUrl,
    trace: 'retain-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
});
