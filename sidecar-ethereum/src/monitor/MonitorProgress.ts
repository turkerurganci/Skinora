import { contiguousThrough, type WatchEntry } from './DepositRegistry.js';

/**
 * T198 (08 §11.4, ⚠ PARA) — how far a deposit has been read AND accepted by
 * the backend. The backend cancels an unpaid marketplace order on this value,
 * so whatever is not certain is not `OK`.
 */

export type MonitorProgressState = 'OK' | 'CATCHING_UP' | 'REFUSED_EVENT' | 'NOT_WATCHED';

export interface MonitorProgress {
  readonly state: MonitorProgressState;
  /** Null unless `OK`. */
  readonly deliveredThroughBlock: bigint | null;
  /** Unix seconds of the last finalized head the scan has passed; null unless `OK`. */
  readonly deliveredThroughTime: number | null;
}

/** A `finalized` head up to which every caught-up deposit has been read. */
export interface PassedHead {
  readonly number: bigint;
  /** Unix seconds — the head's own timestamp. */
  readonly timestamp: number;
  readonly hash?: string;
}

const waiting = (state: Exclude<MonitorProgressState, 'OK'>): MonitorProgress => ({
  state,
  deliveredThroughBlock: null,
  deliveredThroughTime: null,
});

/**
 * @param passed The last head the scan has passed; null while there is none, or
 *   when what was read can no longer be trusted.
 * @param cursor The scanner's live cursor.
 */
export function progressOf(
  entry: WatchEntry | undefined,
  passed: PassedHead | null,
  cursor: bigint | null,
): MonitorProgress {
  if (!entry) return waiting('NOT_WATCHED');
  const scan = entry.scan;
  if (scan.refusedPayment) return waiting('REFUSED_EVENT');
  const through = contiguousThrough(scan);
  if (
    passed === null ||
    cursor === null ||
    through === null ||
    // The history lane, or the live lane's read-back, is still running. The
    // cursor is never behind the passed head, so its time covers `through`.
    through < cursor ||
    // A balance the seen transfers do not explain: one was missed.
    scan.balanceUnexplained ||
    // Only a deposit read from the block the backend persisted is known to have
    // nothing before the read; a bounded read-back cannot say "every transfer".
    entry.watchFromBlock === null ||
    scan.coveredFrom === null ||
    scan.coveredFrom > entry.watchFromBlock
  ) {
    return waiting('CATCHING_UP');
  }
  return {
    state: 'OK',
    deliveredThroughBlock: through,
    deliveredThroughTime: passed.timestamp,
  };
}

/** Whether two `finalized` heads can belong to one chain (finality never replaces a block). */
export function sameChain(a: PassedHead, b: PassedHead): boolean {
  if (a.number === b.number) {
    return (
      a.timestamp === b.timestamp &&
      (a.hash === undefined || b.hash === undefined || a.hash === b.hash)
    );
  }
  return a.number < b.number ? a.timestamp < b.timestamp : a.timestamp > b.timestamp;
}
