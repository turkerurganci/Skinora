import type { Request, Response } from 'express';
import { SidecarError } from '../errors/SidecarError.js';
import type { FinalityStatus } from '../finality/FinalityTracker.js';
import { SERVICE_NETWORK } from '../network.js';
import { OUTFLOW_WINDOW_MS } from '../transfer/TransferGuard.js';
import type { TransferService } from '../transfer/TransferService.js';
import { formatUsdtAmount } from '../transfer/units.js';

/**
 * `GET /api/transfer/outflow-capacity` (T198 — 08 §11.5, ⚠ PARA): the hot
 * wallet's 24-hour cap and what is left of it, computed by the signer's own
 * guard at the last finalized block. Reserves nothing; the signing check has
 * the last word. Anything that keeps the answer from being complete is a 503
 * with one of three codes, and the backend then opens no room.
 */

const NOT_CONFIGURED = new Set(['TRANSFER_LIMIT_NOT_CONFIGURED', 'HOT_WALLET_NOT_CONFIGURED']);
const INCOMPLETE = new Set(['OUTFLOW_HISTORY_INCOMPLETE', 'JOURNAL_BEHIND_CHAIN']);

function codeOf(err: unknown): string {
  const code = err instanceof SidecarError ? err.code : '';
  if (NOT_CONFIGURED.has(code)) return 'TRANSFER_LIMIT_NOT_CONFIGURED';
  return INCOMPLETE.has(code) ? 'OUTFLOW_HISTORY_INCOMPLETE' : 'OUTFLOW_HISTORY_UNAVAILABLE';
}

export function outflowCapacityHandler(
  transfers: Pick<TransferService, 'outflowCapacity'>,
  finality: () => FinalityStatus,
) {
  return async (req: Request, res: Response): Promise<void> => {
    // Taken before the reads: the answer is never younger than it says.
    const readAt = new Date().toISOString();
    try {
      const head = finality();
      if (head.snapshot === null || (head.state !== 'ok' && head.state !== 'backup')) {
        throw new SidecarError(
          `No recent finalized block (${head.state}).`,
          'OUTFLOW_HISTORY_UNAVAILABLE',
          true,
        );
      }
      const { cap, onChain, inFlight, maxSingle } = await transfers.outflowCapacity(
        head.snapshot.number,
      );
      const left = cap - onChain - inFlight;
      res.status(200).json({
        network: SERVICE_NETWORK,
        token: 'USDT',
        windowHours: OUTFLOW_WINDOW_MS / 3_600_000,
        dailyCap: formatUsdtAmount(cap),
        usedOnChain: formatUsdtAmount(onChain),
        inFlight: formatUsdtAmount(inFlight),
        remaining: formatUsdtAmount(left > 0n ? left : 0n),
        maxSingleTransfer: formatUsdtAmount(maxSingle),
        readAt,
      });
    } catch (err) {
      const error = codeOf(err);
      req.log.warn({ error, reason: (err as Error).message }, 'Outflow capacity not answered');
      res.status(503).json({
        error,
        message: 'The remaining outflow cannot be stated.',
        retryable: error !== 'TRANSFER_LIMIT_NOT_CONFIGURED',
      });
    }
  };
}
