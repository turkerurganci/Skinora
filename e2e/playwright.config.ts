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
 * settlement-verification on a five-minute cron, then the payout queue, dispatch
 * and confirmation jobs on per-minute ones. Worst case that is ~8 minutes on top
 * of the flow itself, which does not fit inside 12.
 *
 * T172g raised it again, 20 to 30 minutes. The settlement is a trace
 * settlement: the item must be seen twice in the buyer's unprotected context,
 * and the two sightings are two ticks of that same five-minute cron, so one
 * verdict now costs up to ~10 minutes instead of ~5 (the 60-minute gap between
 * sightings and the 15-minute read interval are shortened to 1 minute by
 * seedHappyPath; the cron is a const). Worst case to COMPLETED is ~10 + ~8
 * minutes on top of the flow, and the emergency-hold scenario adds a 5.5-minute
 * parked window that must span a whole cron period. The settlement-trace suite's
 * protected-then-released scenario adds one more tick (~5) in front of that.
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
