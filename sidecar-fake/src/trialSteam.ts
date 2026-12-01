import type { Server } from 'http';
import { buildTrialSteamApp } from './trial/steamApp.js';
import { buildControlApp } from './trial/controlServer.js';
import { Journal } from './trial/journal.js';
import { TrialMetrics } from './trial/metrics.js';
import { StateFile } from './trial/trialState.js';
import {
  checkTrialStartup,
  DEFAULT_DEPS,
  TrialStartupError,
  type StartupDeps,
} from './trial/startupGuard.js';
import { createTrialLogger, type TrialLogger } from './trial/trialLogger.js';

/**
 * T172d — entry point of the TRIAL Steam simulation (`node dist/trialSteam.js`,
 * compose overlay `docker-compose.trial.steam-fake.yml`). The e2e entry point
 * (`index.ts`) is untouched.
 *
 * Loads ONLY the Steam surface: no blockchain router, no payment levers, no
 * database client, no webhook signer (import-graph test, trialSteam.test.ts).
 * Two listeners:
 *   • 0.0.0.0:5100 — the backend's Steam surface (/health, /metrics, /api/*).
 *   • 127.0.0.1:5199 — the control listener, reachable only from inside the
 *     container (CLI: `node dist/steamFakeCli.js`).
 * State and journal live in STEAM_FAKE_STATE_DIR (the state volume).
 */

export const STEAM_PORT = 5100;
export const CONTROL_PORT = 5199;
export const CONTROL_HOST = '127.0.0.1';
export const DEFAULT_STATE_DIR = '/var/lib/skinora-steam-fake';

export interface TrialServers {
  steam: Server;
  control: Server;
  logger: TrialLogger;
  close: () => Promise<void>;
}

export interface StartOptions {
  env?: Readonly<Record<string, string | undefined>>;
  deps?: StartupDeps;
  steamPort?: number;
  controlPort?: number;
  logger?: TrialLogger;
}

function listen(server: Server): Promise<void> {
  return new Promise((resolve, reject) => {
    server.once('listening', () => resolve());
    server.once('error', reject);
  });
}

/** Run every start check, load the state, open both listeners. Throws on any failure. */
export async function startTrialSteam(opts: StartOptions = {}): Promise<TrialServers> {
  const env = opts.env ?? process.env;
  const startup = checkTrialStartup(env, opts.deps ?? DEFAULT_DEPS);
  const logger =
    opts.logger ??
    createTrialLogger({
      level: env.LOG_LEVEL || 'info',
      lokiUrl: env.LOKI_URL || undefined,
      environment: env.NODE_ENV || 'production',
    });

  const dir = (env.STEAM_FAKE_STATE_DIR ?? '').trim() || DEFAULT_STATE_DIR;
  const state = new StateFile(dir);
  const restored = state.load();
  const journal = new Journal(dir);
  const metrics = new TrialMetrics();

  const steam = buildTrialSteamApp({ internalKey: startup.internalKey, metrics, logger }).listen(
    opts.steamPort ?? STEAM_PORT,
    '0.0.0.0',
  );
  await listen(steam);
  const control = buildControlApp({ state, journal, metrics, logger }).listen(
    opts.controlPort ?? CONTROL_PORT,
    CONTROL_HOST,
  );
  await listen(control);

  // The one line an operator greps for: the simulation is up, where its key came from.
  logger.warn(
    {
      event: 'STEAM_FAKE_ACTIVE',
      internalKeySource: startup.internalKeySource,
      tronNetwork: startup.tronNetwork,
      ethereumNetwork: startup.ethereumNetwork,
      stateDir: dir,
      stateRestored: restored,
      journalLines: journal.lineCount(),
    },
    'STEAM_FAKE_ACTIVE — trial Steam simulation listening (backend surface 5100, control 127.0.0.1:5199). Never on mainnet.',
  );

  const close = async () => {
    await Promise.all(
      [steam, control].map((s) => new Promise<void>((resolve) => s.close(() => resolve()))),
    );
  };
  return { steam, control, logger, close };
}

if (require.main === module) {
  startTrialSteam()
    .then((servers) => {
      const shutdown = (signal: string) => {
        servers.logger.info({ signal }, 'Graceful shutdown started');
        const force = setTimeout(() => process.exit(1), 10_000);
        force.unref();
        void servers.close().then(() => process.exit(0));
      };
      process.on('SIGTERM', () => shutdown('SIGTERM'));
      process.on('SIGINT', () => shutdown('SIGINT'));
    })
    .catch((err: unknown) => {
      const code = err instanceof TrialStartupError ? err.code : 'STEAM_FAKE_START_FAILED';
      const message = err instanceof Error ? err.message : String(err);
      // stderr, plain: the logger may not exist yet. Never a secret value.
      process.stderr.write(
        JSON.stringify({ level: 'fatal', service: 'skinora-steam-fake', code, message }) + '\n',
      );
      process.exit(1);
    });
}
