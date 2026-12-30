import type { Request, Response } from 'express';
import { checksummedEvmAddress } from '../address/evmAddress.js';
import type { MonitorProgress } from '../monitor/MonitorProgress.js';
import { SERVICE_NETWORK } from '../network.js';

/**
 * `POST /api/monitor/progress { network, addresses }` (T198 — 08 §11.4, ⚠ PARA)
 * → `200 { network, readAt, addresses: [{ address, state,
 * deliveredThroughBlock, deliveredThroughTime }] }`. Answered from memory: no
 * provider request, so the backend may ask every 30 seconds.
 */

const MAX_ADDRESSES = 100;

/** Unix seconds → `2026-12-27T18:05:11Z` (block times have no fraction). */
function blockTime(seconds: number): string {
  return new Date(seconds * 1000).toISOString().replace('.000Z', 'Z');
}

export function monitorProgressHandler(progress: (address: string) => MonitorProgress) {
  return (req: Request, res: Response): void => {
    const raw = (req.body as { addresses?: unknown } | undefined)?.addresses;
    if (
      !Array.isArray(raw) ||
      raw.length === 0 ||
      raw.length > MAX_ADDRESSES ||
      !raw.every((a) => typeof a === 'string' && checksummedEvmAddress(a) !== null)
    ) {
      res.status(400).json({
        error: 'INVALID_PROGRESS_REQUEST',
        message: `Field "addresses" must hold 1 to ${MAX_ADDRESSES} Ethereum addresses.`,
      });
      return;
    }
    res.status(200).json({
      network: SERVICE_NETWORK,
      readAt: new Date().toISOString(),
      addresses: (raw as string[]).map((address) => {
        const p = progress(address);
        return {
          address,
          state: p.state,
          deliveredThroughBlock: p.deliveredThroughBlock?.toString() ?? null,
          deliveredThroughTime:
            p.deliveredThroughTime === null ? null : blockTime(p.deliveredThroughTime),
        };
      }),
    });
  };
}
