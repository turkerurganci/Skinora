import { test, expect } from '@playwright/test';
import {
  seedHappyPath,
  getSettlementState,
  getChainRows,
  releaseProtectionAndOpenSettlement,
  setPayoutEligibleNow,
  pollSettlementState,
  pollSettlementVerified,
  SETTLEMENT_POLL_TIMEOUT_MS,
  closePool,
  seed,
} from '../src/db';
import { mintAccessToken } from '../src/jwt';
import * as api from '../src/api';

/**
 * T172g — the trace settlement (02 §4.5.1) against Steam's Trade Protection,
 * on the docker-compose.e2e.yml stack. Since July 2025 a received item sits in
 * the receiver's "Trade-protected Items" (context 16) for 7 days and the sender
 * can reverse the trade meanwhile; only after it reaches context 2 is the trade
 * final. The fake sidecar models exactly that (every `/__e2e/steam/trade`
 * leaves the receiver's copy protected for 7 days unless told otherwise), and
 * the platform settles on the item's certificate trace, not on a class count:
 *
 *   1. Protection running → delivery is recorded (the buyer confirmed) but the
 *      settlement WAITS: the job reads the buyer's partner inventory, finds the
 *      item in context 16 and stamps nothing but the round. When the protection
 *      ends, two context-2 sightings later it verifies, and the payout follows
 *      to COMPLETED.
 *   2. An item with no certificate cannot be listed (422 ITEM_NOT_TRACEABLE):
 *      the whole settlement rests on the trace, so a listing without one is
 *      refused up front (owner decision S2).
 *   3. The seller reverses the trade while the buyer's copy is still protected:
 *      the item leaves the buyer, the settlement does not verify and does not
 *      pay — it escalates to an admin.
 *
 * Levers, all on the fake or in the DB, none on a verdict: the protection is
 * ended on the fake (`expire-protection`), the eligibility clock is brought
 * forward (DEPLOY_RUNBOOK §G.4 control 10a), and seedHappyPath shortens the
 * two settlement settings (second-sighting gap and read interval, seeded 60 and
 * 15 minutes) to 1 minute. The cron itself is a five-minute const, so a verdict
 * costs real time: scenario 1 spends up to ~15 minutes before COMPLETED's
 * payout pipeline, scenario 3 up to ~5.
 */

test.beforeEach(async () => {
  await api.resetFakeSteamState();
});

test.afterAll(async () => {
  await api.resetFakeSteamState();
  await closePool();
});

function tokens(): { sellerToken: string; buyerToken: string } {
  return {
    sellerToken: mintAccessToken({ userId: seed.sellerId, steamId: seed.sellerSteamId }),
    buyerToken: mintAccessToken({ userId: seed.buyerId, steamId: seed.buyerSteamId }),
  };
}

function errorCodeOf(body: unknown): unknown {
  return ((body as Record<string, unknown> | null)?.error as Record<string, unknown> | undefined)
    ?.code;
}

/** Fresh seed → create → accept → confirm-ready → pay → trade (protected 7
 *  days) → buyer confirms receipt → ITEM_DELIVERED. Returns the id the buyer's
 *  copy now carries (Steam rotates it, 06 §8.4). */
async function driveToDeliveredUnderProtection(): Promise<{
  txId: string;
  buyerToken: string;
  buyerAssetId: string;
}> {
  await seedHappyPath();
  const { sellerToken, buyerToken } = tokens();

  const create = await api.createTransaction(sellerToken, {
    itemAssetId: seed.itemAssetId,
    stablecoin: 'USDT',
    price: seed.price,
    paymentTimeoutHours: 1,
    buyerIdentificationMethod: 'STEAM_ID',
    buyerSteamId: seed.buyerSteamId,
  });
  expect(create.ok, `create failed: ${JSON.stringify(create.body)}`).toBeTruthy();
  const txId = String(api.unwrap(create.body).id);

  const accept = await api.acceptTransaction(buyerToken, txId, seed.buyerRefundAddress);
  expect(accept.ok, `accept failed: ${JSON.stringify(accept.body)}`).toBeTruthy();
  const ready = await api.confirmReady(sellerToken, txId);
  expect(ready.ok, `confirm-ready failed: ${JSON.stringify(ready.body)}`).toBeTruthy();

  // T172g — confirm-ready reads the buyer's partner inventory for the trace
  // baseline; a buyer who already held the item's trace would be unsettleable
  // by this route (SETTLEMENT_TRACE_ALREADY_HELD).
  const baselined = await getSettlementState(txId);
  expect(baselined?.buyerBaselineCapturedAt, 'buyer baseline not captured').not.toBeNull();

  const pay = await api.payViaFake(txId);
  expect(pay.ok, `pay failed: ${JSON.stringify(pay.body)}`).toBeTruthy();
  await api.pollStatus(buyerToken, txId, 'PAYMENT_RECEIVED', { timeoutMs: 90_000 });

  // The fake's default: the buyer's copy is trade protected for 7 days.
  const trade = await api.simulateFakeTrade(
    seed.sellerSteamId,
    seed.buyerSteamId,
    seed.itemAssetId,
  );
  expect(trade.ok, `trade failed: ${JSON.stringify(trade.body)}`).toBeTruthy();
  const buyerAssetId = api.newAssetIdOf(trade);

  const receipt = await api.confirmReceipt(buyerToken, txId);
  expect(receipt.ok, `confirm-receipt failed: ${JSON.stringify(receipt.body)}`).toBeTruthy();
  expect(api.unwrap(receipt.body).status).toBe('ITEM_DELIVERED');

  return { txId, buyerToken, buyerAssetId };
}

test('delivered under trade protection: settlement waits in context 16, verifies two sightings after it ends, then pays out', async () => {
  const { txId, buyerToken, buyerAssetId } = await driveToDeliveredUnderProtection();

  // Delivery is recorded, nothing is verified.
  const delivered = await getSettlementState(txId);
  expect(delivered?.status).toBe('ITEM_DELIVERED');
  expect(delivered?.settlementVerifiedAt).toBeNull();

  // The settlement window is due, but the buyer's copy is still protected. The
  // protection is NOT ended here: the job must read the buyer, find the item in
  // context 16 and wait. SettlementCheckedAt is stamped by every round that
  // READS (including the ones that conclude nothing), so its appearance is the
  // proof that a round ran against a protected item — and the three columns
  // below are the proof that it concluded nothing.
  await setPayoutEligibleNow(txId);
  const waited = await pollSettlementState(txId, (s) => s.settlementCheckedAt !== null, {
    timeoutMs: 420_000,
  });
  expect(
    waited?.settlementCheckedAt,
    `no settlement round ran: ${JSON.stringify(waited)}`,
  ).not.toBeNull();
  expect(waited?.settlementVerifiedAt, 'verified while the item was protected').toBeNull();
  expect(
    waited?.settlementUnprotectedFirstSeenAt,
    'a context-2 sighting was stamped while the item was protected',
  ).toBeNull();
  expect(waited?.settlementEscalatedAt, 'waiting on protection must not escalate').toBeNull();
  expect(waited?.status).toBe('ITEM_DELIVERED');
  // Nothing may have been queued toward the seller meanwhile.
  expect(
    (await getChainRows(txId)).filter((r) => r.type === 'SELLER_PAYOUT'),
    'a payout was queued during the protection',
  ).toHaveLength(0);

  // Protection ends (context 16 → 2): first sighting, then — at least a minute
  // later (seeded) — the second, and only then the verdict.
  await releaseProtectionAndOpenSettlement(txId, buyerAssetId);
  const verified = await pollSettlementVerified(txId);
  expect(
    verified?.settlementVerifiedAt,
    `settlement never verified after the protection ended: ${JSON.stringify(verified)}`,
  ).toBeTruthy();
  expect(
    verified?.settlementUnprotectedFirstSeenAt,
    'verified without a recorded first context-2 sighting',
  ).not.toBeNull();
  // Two DIFFERENT rounds: the verifying round is later than the first sighting
  // by at least the seeded gap (1 minute).
  expect(
    verified!.settlementVerifiedAt!.getTime() -
      verified!.settlementUnprotectedFirstSeenAt!.getTime(),
  ).toBeGreaterThanOrEqual(60_000);

  // The payout pipeline follows the stamp (sweep → payout, each on its own cron).
  const completed = await api.pollStatus(buyerToken, txId, 'COMPLETED', { timeoutMs: 480_000 });
  expect(completed).toBe('COMPLETED');
});

test('an item with no certificate cannot be listed: 422 ITEM_NOT_TRACEABLE', async () => {
  await seedHappyPath();
  const { sellerToken } = tokens();

  // Same item the other scenarios list, but seeded WITHOUT a certificate. The
  // fake otherwise certifies every item it seeds.
  const seeded = await api.setFakeInventory(seed.sellerSteamId, {
    items: [
      {
        catalog: 'AK47_REDLINE',
        assetId: seed.itemAssetId,
        name: seed.itemMarketHashName,
        marketHashName: seed.itemMarketHashName,
        traceable: false,
      },
    ],
  });
  expect(
    seeded.ok,
    `seeding the uncertified item failed: ${JSON.stringify(seeded.body)}`,
  ).toBeTruthy();

  const create = await api.createTransaction(sellerToken, {
    itemAssetId: seed.itemAssetId,
    stablecoin: 'USDT',
    price: seed.price,
    paymentTimeoutHours: 1,
    buyerIdentificationMethod: 'STEAM_ID',
    buyerSteamId: seed.buyerSteamId,
  });
  expect(create.status, `body: ${JSON.stringify(create.body)}`).toBe(422);
  expect(errorCodeOf(create.body)).toBe('ITEM_NOT_TRACEABLE');
});

test('the seller reverses the trade during the protection: the settlement does not verify or pay, it escalates to an admin', async () => {
  const { txId, buyerToken, buyerAssetId } = await driveToDeliveredUnderProtection();

  // Steam allows the reversal only while the buyer's copy is protected — which
  // is exactly the window the settlement exists to cover. The item goes back to
  // the seller under its ORIGINAL asset id (the fake refuses once the copy is no
  // longer protected, so this also pins that the protection was really on).
  const reversed = await api.reverseFakeTrade(seed.buyerSteamId, seed.sellerSteamId, buyerAssetId, {
    newAssetId: seed.itemAssetId,
  });
  expect(reversed.ok, `reversal failed: ${JSON.stringify(reversed.body)}`).toBeTruthy();

  // Window due (a protected item that left needs no protection ended): the job
  // finds the trace in neither of the buyer's contexts. That is the departure
  // the settlement may not call verified and must not call a buyer's resale
  // either — a human decides. Which of the two escalation reasons the job
  // writes depends on whether any earlier round WATCHED the item leave the
  // seller (the buyer's confirmation alone leaves no such observation, so
  // AMBIGUOUS_DEPARTURE is the expected one here; REVERSAL_GATED covers a delivery
  // round that did see it), and both are admin cases.
  //
  // An anomaly escalates only when two reads IN A ROW show it (T172g
  // validation round 1, B-1/B-4): the first round only stamps
  // SettlementAnomalySeenAt and waits, so the escalation costs two ticks of
  // the five-minute cron — the same budget as a verdict.
  await setPayoutEligibleNow(txId);
  const escalated = await pollSettlementState(txId, (s) => s.settlementEscalatedAt !== null, {
    timeoutMs: SETTLEMENT_POLL_TIMEOUT_MS,
  });
  expect(
    escalated?.settlementEscalatedAt,
    `settlement never escalated: ${JSON.stringify(escalated)}`,
  ).not.toBeNull();
  expect(['SETTLEMENT_AMBIGUOUS_DEPARTURE', 'SETTLEMENT_REVERSAL_GATED']).toContain(
    escalated?.settlementEscalationReason,
  );

  // The decisive negatives: not verified, not paid, not completed.
  expect(escalated?.settlementVerifiedAt, 'a reversed trade was verified').toBeNull();
  expect(escalated?.status).toBe('ITEM_DELIVERED');
  expect(
    (await getChainRows(txId)).filter((r) => r.type === 'SELLER_PAYOUT'),
    'a payout was queued for a reversed trade',
  ).toHaveLength(0);
  await api.assertStatusStable(buyerToken, txId, 'ITEM_DELIVERED', { durationMs: 15_000 });
});
