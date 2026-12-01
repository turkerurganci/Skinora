import {
  closeSync,
  existsSync,
  fsyncSync,
  mkdirSync,
  openSync,
  readFileSync,
  renameSync,
  writeSync,
} from 'fs';
import path from 'path';
import {
  InventoryControlError,
  exportSteamState,
  importSteamState,
  type SteamStateSnapshot,
} from '../inventoryStore.js';
import { TrialStartupError } from './startupGuard.js';

/**
 * T172d — trial-only Steam state on top of `inventoryStore`, and its
 * persistence.
 *
 * The real service answers 503 when Steam cannot be asked (trade-hold: key
 * missing / Web API error; limited: profile unreadable). The e2e fake never
 * modelled those branches; the trial needs them drivable, so the two
 * "unavailable" sets live here (the e2e routes do not read them — the e2e
 * entry point stays byte for byte what it was).
 *
 * Persistence: one JSON file in the state volume, written atomically
 * (temporary file + fsync + rename), so a crash mid-write leaves the previous
 * complete state. A file that exists but cannot be parsed or validated stops
 * the start (`STEAM_FAKE_STATE_CORRUPT`): a silently empty inventory would make
 * every seeded item "gone from the seller" — exactly the delivery signal.
 */

const tradeHoldUnavailable = new Set<string>();
const limitedUnavailable = new Set<string>();

export function setTradeHoldUnavailable(steamId: string, unavailable: boolean): void {
  if (unavailable) tradeHoldUnavailable.add(steamId);
  else tradeHoldUnavailable.delete(steamId);
}

export function isTradeHoldUnavailable(steamId: string): boolean {
  return tradeHoldUnavailable.has(steamId);
}

export function setLimitedUnavailable(steamId: string, unavailable: boolean): void {
  if (unavailable) limitedUnavailable.add(steamId);
  else limitedUnavailable.delete(steamId);
}

export function isLimitedUnavailable(steamId: string): boolean {
  return limitedUnavailable.has(steamId);
}

export const STATE_VERSION = 1;

export interface TrialStateFile extends SteamStateSnapshot {
  version: number;
  tradeHoldUnavailable: string[];
  limitedUnavailable: string[];
}

export function exportTrialState(): TrialStateFile {
  return {
    version: STATE_VERSION,
    ...exportSteamState(),
    tradeHoldUnavailable: [...tradeHoldUnavailable].sort(),
    limitedUnavailable: [...limitedUnavailable].sort(),
  };
}

/** Replace everything with a snapshot; validation failure replaces nothing. */
export function importTrialState(raw: unknown): void {
  if (raw === null || typeof raw !== 'object') {
    throw new InventoryControlError('state must be an object');
  }
  const state = raw as Partial<TrialStateFile>;
  if (state.version !== STATE_VERSION) {
    throw new InventoryControlError(
      `state version ${String(state.version)} is not ${STATE_VERSION}`,
    );
  }
  const ids = (value: unknown, name: string): string[] => {
    if (value === undefined) return [];
    if (!Array.isArray(value) || value.some((v) => typeof v !== 'string')) {
      throw new InventoryControlError(`state.${name} must be an array of steamIds`);
    }
    return value as string[];
  };
  const holds = ids(state.tradeHoldUnavailable, 'tradeHoldUnavailable');
  const limited = ids(state.limitedUnavailable, 'limitedUnavailable');
  importSteamState(state);
  tradeHoldUnavailable.clear();
  limitedUnavailable.clear();
  for (const id of holds) tradeHoldUnavailable.add(id);
  for (const id of limited) limitedUnavailable.add(id);
}

export function resetTrialState(): void {
  importTrialState({
    version: STATE_VERSION,
    inventories: {},
    tradeHolds: {},
    limitedAccounts: {},
    tradeHoldUnavailable: [],
    limitedUnavailable: [],
  });
}

/** The state file in the volume. */
export class StateFile {
  readonly file: string;

  constructor(readonly dir: string) {
    this.file = path.join(dir, 'state.json');
  }

  /**
   * Load the saved state into memory. Missing file → nothing to load (first
   * start), `false`. Unreadable / unparsable / invalid → throws
   * STEAM_FAKE_STATE_CORRUPT and the process does not start.
   */
  load(): boolean {
    if (!existsSync(this.file)) return false;
    let parsed: unknown;
    try {
      parsed = JSON.parse(readFileSync(this.file, 'utf8'));
    } catch (err) {
      throw new TrialStartupError(
        'STEAM_FAKE_STATE_CORRUPT',
        `${this.file} cannot be read as JSON (${(err as Error).message}). Fix or move the file — ` +
          `the simulation does not start on an unknown state.`,
      );
    }
    try {
      importTrialState(parsed);
    } catch (err) {
      throw new TrialStartupError(
        'STEAM_FAKE_STATE_CORRUPT',
        `${this.file} is not a valid state (${(err as Error).message}).`,
      );
    }
    return true;
  }

  /** Atomic write: temp file in the same directory, fsync, rename over the old one. */
  save(): void {
    mkdirSync(this.dir, { recursive: true });
    const tmp = `${this.file}.${process.pid}.tmp`;
    const fd = openSync(tmp, 'w', 0o600);
    try {
      writeSync(fd, JSON.stringify(exportTrialState(), null, 2) + '\n');
      fsyncSync(fd);
    } finally {
      closeSync(fd);
    }
    renameSync(tmp, this.file);
  }
}
