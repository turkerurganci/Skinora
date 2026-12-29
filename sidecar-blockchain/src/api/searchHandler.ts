import type { Request, Response } from 'express';
import { logger } from '../logger.js';
import { SidecarError } from '../errors/SidecarError.js';
import type { TransferSearcher } from '../transfer/TransferSearcher.js';
import { tronHex20 } from '../transfer/TransferVerifier.js';
import { amountUnits6 } from './verifyHandler.js';

/**
 * `POST /api/transfer/search { network, token, from, to, amount, sinceMs }`
 * (T179) → `200 { matches: [{ txHash, blockTimestampMs }], solidBlockTimestampMs }`.
 *
 * Read-only. The backend's retry tool asks it before a failed row is opened
 * again. 400 for anything not exactly shaped; 502 when the chain cannot be
 * read completely — the backend refuses then, never "nothing found".
 */

const AMOUNT = /^\d+(\.\d{1,6})?$/;

export function searchHandler(searcher: TransferSearcher) {
  return async (req: Request, res: Response): Promise<void> => {
    const b = (req.body ?? {}) as Record<string, unknown>;
    const token = b.token === 'USDT' || b.token === 'USDC' ? b.token : null;
    const from = typeof b.from === 'string' && tronHex20(b.from) !== null ? b.from : null;
    const to = typeof b.to === 'string' && tronHex20(b.to) !== null ? b.to : null;
    const amount = typeof b.amount === 'string' && AMOUNT.test(b.amount) ? b.amount : null;
    const sinceMs =
      typeof b.sinceMs === 'number' && Number.isSafeInteger(b.sinceMs) && b.sinceMs > 0
        ? b.sinceMs
        : null;
    if (!token || !from || !to || amount === null || sinceMs === null) {
      res.status(400).json({
        error: 'INVALID_SEARCH_REQUEST',
        message:
          'Fields {token (USDT|USDC), from, to (TRON addresses), amount (≤ 6 decimals), sinceMs (Unix ms)} are required.',
      });
      return;
    }
    try {
      const result = await searcher.search({
        token,
        from,
        to,
        amountUnits: amountUnits6(amount),
        sinceMs,
      });
      res.status(200).json(result);
    } catch (err) {
      if (err instanceof SidecarError) {
        res.status(err.retryable ? 502 : 400).json({ error: err.code, message: err.message });
        return;
      }
      logger.error({ err: (err as Error).message, from, to }, 'Transfer search failed');
      res
        .status(502)
        .json({ error: 'TRANSFER_SEARCH_FAILED', message: 'The node could not answer.' });
    }
  };
}
