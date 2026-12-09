import { describe, expect, it } from 'vitest';
import {
  STEAM_ID64_INDIVIDUAL_BASE,
  steamId64ToAccountId,
  tradeOfferPageReferer,
} from './tradeOfferReferer.js';

/**
 * T172h — acceptance criteria (1) and (5): the Referer's shape. The measured
 * pair (2026-12-09, t172g_service_first_read): buyer A 76561199053273410 →
 * partner=1093007682 (the trade URL's 32-bit account id).
 */
const BUYER = '76561199053273410';
const BUYER_ACCOUNT_ID = '1093007682';
const TOKEN = 'AbC-12_x';

describe('trade offer page Referer (T172h)', () => {
  it('64-bit → 32-bit: the measured buyer maps to the measured partner id', () => {
    expect(steamId64ToAccountId(BUYER)).toBe(BUYER_ACCOUNT_ID);
    expect(STEAM_ID64_INDIVIDUAL_BASE).toBe(76561197960265728n);
    // The platform account C of the same measurement.
    expect(steamId64ToAccountId('76561198592067949')).toBe('631802221');
  });

  it.each([
    ['the base itself (account id 0)', '76561197960265728'],
    ['below the base', '76561190000000000'],
    ['above base + 2^32 − 1', (STEAM_ID64_INDIVIDUAL_BASE + 0x100000000n).toString()],
    ['not 17 digits', '7656119905327341'],
    ['not digits', '7656119905327341x'],
    ['empty', ''],
  ])('no account id for %s', (_label, id) => {
    expect(steamId64ToAccountId(id)).toBeNull();
  });

  it('the edges of the individual range', () => {
    expect(steamId64ToAccountId((STEAM_ID64_INDIVIDUAL_BASE + 1n).toString())).toBe('1');
    expect(steamId64ToAccountId((STEAM_ID64_INDIVIDUAL_BASE + 0xffffffffn).toString())).toBe(
      '4294967295',
    );
  });

  it('is exactly the trade offer page with the 32-bit partner and the token', () => {
    expect(tradeOfferPageReferer(BUYER, TOKEN)).toBe(
      `https://steamcommunity.com/tradeoffer/new/?partner=${BUYER_ACCOUNT_ID}&token=${TOKEN}`,
    );
  });

  it.each([
    ['no partner', null, TOKEN],
    ['no token', BUYER, null],
    ['an empty token', BUYER, ''],
    ['a 21-character token', BUYER, 'a'.repeat(21)],
    ['a token with a bad character', BUYER, 'ab&partner=1'],
    ['a partner outside the individual range', '76561190000000000', TOKEN],
  ])('no Referer with %s', (_label, partner, token) => {
    expect(tradeOfferPageReferer(partner, token)).toBeNull();
  });
});
