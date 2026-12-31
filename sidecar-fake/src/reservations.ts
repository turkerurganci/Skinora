import { randomUUID } from 'crypto';
import { getLimitedAccount } from './inventoryStore.js';

/**
 * T186 — the reservation route of the real Steam service (08 §11.2), as far as
 * the backend can see it: everything asked for is granted, up to `maxReads`
 * (samples first), and a trade check made with a reservation reports the samples
 * it was granted. There is no limit, no "busy", no expiry and no 24-hour record
 * here (so `acceptKnownClean` never leaves samples out: a driven "limited" flag
 * must show at once); those are tested on the real service and on the backend's
 * own fakes.
 */
interface Answer {
  status: number;
  body: Record<string, unknown>;
}

const STEAM_ID64 = /^7656119[0-9]{10}$/;
const MARKET_CLASSES: readonly unknown[] = [
  'MARKET_VERIFY',
  'MARKET_APPROVE',
  'MARKET_BUY',
  'MARKET_PUBLISH',
  'MARKET_BACKGROUND',
];
/** Enough for any test run; the oldest goes first. */
const MAX_KEPT = 1_000;

const grantedSamples = new Map<string, number>();

function isWhole(value: unknown, min: number, max: number): value is number {
  return Number.isInteger(value) && (value as number) >= min && (value as number) <= max;
}

export function reservationResponse(raw: unknown): Answer {
  const body = (raw ?? {}) as Record<string, unknown>;
  const { queueClass, inventory, tradeCheck, tradeSamples = 0, marketLimitPerMinute } = body;
  const acceptKnownClean = body.acceptKnownClean ?? false;
  const maxReads = body.maxReads ?? 4;
  const steamIdOk = (value: unknown): boolean =>
    value === undefined || value === null || (typeof value === 'string' && STEAM_ID64.test(value));
  const valid =
    MARKET_CLASSES.includes(queueClass) &&
    steamIdOk(inventory) &&
    steamIdOk(tradeCheck) &&
    isWhole(tradeSamples, 0, 3) &&
    isWhole(marketLimitPerMinute, 1, 10) &&
    typeof acceptKnownClean === 'boolean' &&
    isWhole(maxReads, 1, 4) &&
    (tradeSamples === 0 ? Boolean(inventory) : Boolean(tradeCheck));
  if (!valid) return { status: 400, body: { error: 'invalid reservation request' } };

  const reservationId = randomUUID();
  const samples = Math.min(tradeSamples as number, maxReads as number);
  grantedSamples.set(reservationId, samples);
  if (grantedSamples.size > MAX_KEPT) {
    grantedSamples.delete(grantedSamples.keys().next().value as string);
  }
  return {
    status: 200,
    body: {
      reservationId,
      granted: {
        inventory: Boolean(inventory) && samples < (maxReads as number),
        tradeSamples: samples,
      },
      expiresInSeconds: 20,
    },
  };
}

/** `GET /api/account-limited/:steamId`; without a reservation, the P2P answer. */
export function limitedResponse(steamId: string, reservationId: unknown): Answer {
  const { limited } = getLimitedAccount(steamId);
  if (reservationId === undefined) {
    return { status: 200, body: { limited, samples: limited ? 1 : 3, source: 'live' } };
  }
  const granted = grantedSamples.get(String(reservationId)) ?? 0;
  if (granted === 0) {
    return {
      status: 503,
      body: {
        code: 'STEAM_PROFILE_UNREADABLE',
        error: 'The reservation has expired',
        samples: 0,
      },
    };
  }
  return { status: 200, body: { limited, samples: limited ? 1 : granted, source: 'live' } };
}
