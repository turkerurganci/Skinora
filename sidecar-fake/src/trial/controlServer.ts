import express from 'express';
import type { Express } from 'express';
import {
  ControlCommandError,
  executeCommand,
  WRITE_COMMANDS,
  type ControlRequest,
} from './commands.js';
import { redactToken } from '../partnerState.js';
import { exportTrialState, importTrialState, type StateFile } from './trialState.js';
import type { Journal } from './journal.js';
import type { TrialMetrics } from './metrics.js';
import type { TrialLogger } from './trialLogger.js';

/**
 * T172d — the control listener. Bound to 127.0.0.1 INSIDE the container
 * (trialSteam.ts): no other container on the compose network and nothing
 * behind the tunnel can reach it; the operator reaches it with
 * `docker compose exec skinora-steam-fake node dist/steamFakeCli.js …`
 * (host wrapper `scripts/trial/steam-fake.sh`).
 *
 * For a WRITE command: the note is mandatory (the scenario id); the command
 * runs in memory, the state file is saved (on a save failure the in-memory
 * state is rolled back and the command fails), then one journal line, a
 * metric and a log line (→ Loki) are written. A refused write is journalled
 * too, with the reason.
 */
export const CONTROL_PATH = '/control';

/** Args as the journal / log may show them: `token` → `sha256:<12 hex>`. */
export function redactArgs(args: Record<string, unknown>): Record<string, unknown> {
  if (typeof args.token !== 'string' || args.token === '') return args;
  return { ...args, token: redactToken(args.token) };
}

export interface ControlDeps {
  state: StateFile;
  journal: Journal;
  metrics: TrialMetrics;
  logger: TrialLogger;
  now?: () => Date;
}

export function buildControlApp(deps: ControlDeps): Express {
  const now = deps.now ?? (() => new Date());
  const app = express();
  app.disable('x-powered-by');
  app.use(express.json({ limit: '64kb' }));

  app.post(CONTROL_PATH, (req, res) => {
    const body = (req.body ?? {}) as ControlRequest;
    const command = typeof body.command === 'string' ? body.command.trim() : '';
    const rawArgs =
      body.args !== null && typeof body.args === 'object' && !Array.isArray(body.args)
        ? (body.args as Record<string, unknown>)
        : {};
    // T172g — a trade token (link-invalid / link-valid) runs the command as
    // given but reaches the journal and the log only as a short hash.
    const args = redactArgs(rawArgs);
    const note = typeof body.note === 'string' && body.note.trim() !== '' ? body.note.trim() : null;
    const ts = now().toISOString();

    if (command === 'journal') {
      const n = Number(args.tail ?? 20);
      res.json({ ok: true, entries: deps.journal.tail(Number.isFinite(n) && n > 0 ? n : 20) });
      return;
    }

    const isWrite = WRITE_COMMANDS.has(command);
    if (isWrite && note === null) {
      const error = 'every writing command needs --note "<scenario id>" (e.g. --note S5.5)';
      deps.journal.append({ ts, command, args, note, ok: false, error });
      deps.logger.warn({ command, args }, 'steam fake control command refused: no note');
      res.status(400).json({ ok: false, error });
      return;
    }

    const snapshot = exportTrialState();
    try {
      const outcome = executeCommand({ command, args: rawArgs }, now());
      if (outcome.write) {
        try {
          deps.state.save();
        } catch (err) {
          importTrialState(snapshot);
          throw err;
        }
        deps.metrics.incControl(command);
        deps.journal.append({
          ts,
          command,
          args,
          note,
          ok: true,
          result: outcome.result,
          before: outcome.before,
          after: outcome.after,
        });
        deps.logger.info(
          { command, args, note, result: outcome.result },
          'steam fake control command',
        );
      }
      res.json({ ok: true, command, result: outcome.result });
    } catch (err) {
      const status = err instanceof ControlCommandError ? 400 : 500;
      const error = err instanceof Error ? err.message : String(err);
      // A failed write leaves no half-applied change behind.
      if (isWrite) importTrialState(snapshot);
      if (isWrite) deps.journal.append({ ts, command, args, note, ok: false, error });
      deps.logger.warn({ command, args, note, error }, 'steam fake control command failed');
      res.status(status).json({ ok: false, error });
    }
  });

  app.use((_req, res) => {
    res.status(404).json({ ok: false, error: 'Not found' });
  });

  return app;
}
