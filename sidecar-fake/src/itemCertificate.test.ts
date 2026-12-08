import { describe, expect, it } from 'vitest';
import {
  CertificateFormatError,
  decodeItemCertificate,
  encodeItemCertificate,
  float32Bits,
  float32FromBits,
  type CertificateFields,
} from './itemCertificate.js';

/**
 * T172g — the certificate codec against REAL certificates. The S18 sample is the
 * one in the sidecar contract §6; the other two are the 2026-12-08 evidence
 * files (`tec9_properties_A_aug.txt`, `inventory_B_before_S18.json`) — the same
 * Tec-9, three asset ids, three XOR keys.
 */

const S18 = '0111AA919990CD00191F210329003105399085B9F102419B0469828181810D711948930B75';
const AUG = '1000949D87EC54080E301238112014288194A8E013508A1578849090901C60086F2673D0';
const BEFORE_S18 = '5C4C81C48F87945D44427C5E745D6C5864CDD8E4AC5F1CC65934DFDCDCDC502C44C4A97E2C';

const S18_FIELDS: CertificateFields = {
  itemId: '54796879915',
  defindex: 30,
  paintindex: 2,
  rarity: 1,
  quality: 4,
  paintwearBits: 0x3e0e0211,
  paintseed: 666,
  inventory: 3221225475,
  origin: 24,
};

describe('decodeItemCertificate — the real S18 sample, byte by byte', () => {
  it('decodes every field the contract lists', () => {
    const decoded = decodeItemCertificate(S18);
    expect(decoded.key).toBe(0x01);
    expect(decoded.fields).toEqual(S18_FIELDS);
    // The trace is the bits; the 6-digit text the real service sent is a rounding of them.
    expect(float32FromBits(decoded.fields.paintwearBits!).toFixed(6)).toBe('0.138680');
    expect(decoded.checksum).toHaveLength(4);
  });

  it('decodes the two other recorded certificates of the same Tec-9 to the same trace', () => {
    const ids: string[] = [];
    for (const hex of [AUG, BEFORE_S18]) {
      const { fields } = decodeItemCertificate(hex);
      expect(fields).toMatchObject({
        defindex: 30,
        paintindex: 2,
        paintwearBits: 0x3e0e0211,
        paintseed: 666,
      });
      ids.push(fields.itemId);
    }
    expect(ids.sort()).toEqual(['18514036356', '53879295069']);
  });
});

describe('encodeItemCertificate — same fields, same protobuf as Steam', () => {
  it('reproduces the S18 protobuf exactly (key and checksum aside)', () => {
    const real = decodeItemCertificate(S18);
    const ours = decodeItemCertificate(encodeItemCertificate(S18_FIELDS, real.key));
    expect(ours.protobuf.equals(real.protobuf)).toBe(true);
    // With the same key everything but the 4 checksum bytes (8 hex chars) is identical.
    expect(encodeItemCertificate(S18_FIELDS, real.key).slice(0, -8)).toBe(S18.slice(0, -8));
  });

  it('reproduces the other two real protobufs from their decoded fields', () => {
    for (const hex of [AUG, BEFORE_S18]) {
      const real = decodeItemCertificate(hex);
      const ours = decodeItemCertificate(encodeItemCertificate(real.fields, real.key));
      expect(ours.protobuf.equals(real.protobuf)).toBe(true);
    }
  });

  it('round-trips stickers and keychains bit for bit', () => {
    const fields: CertificateFields = {
      ...S18_FIELDS,
      stickers: [
        { slot: 0, stickerId: 4567, wearBits: float32Bits(0.25) },
        {
          slot: 3,
          stickerId: 76,
          offsetXBits: float32Bits(-0.125),
          offsetYBits: float32Bits(0.5),
          offsetZBits: float32Bits(0),
        },
      ],
      keychains: [{ slot: 0, stickerId: 12, offsetXBits: float32Bits(1.5), pattern: 31337 }],
    };
    const hex = encodeItemCertificate(fields);
    expect(hex).toMatch(/^[0-9A-F]+$/);
    expect(decodeItemCertificate(hex).fields).toEqual(fields);
  });

  it('is upper-case hex with plain[0] = 0 under any key', () => {
    for (const key of [0x00, 0x7f, 0xff]) {
      const hex = encodeItemCertificate(S18_FIELDS, key);
      expect(hex).toBe(hex.toUpperCase());
      expect(parseInt(hex.slice(0, 2), 16)).toBe(key);
      expect(decodeItemCertificate(hex).fields).toEqual(S18_FIELDS);
    }
  });

  it('defaults to a key derived from the item id, so a re-encode is stable', () => {
    expect(encodeItemCertificate(S18_FIELDS)).toBe(encodeItemCertificate(S18_FIELDS));
  });

  it('refuses a non-decimal item id and out-of-range fields', () => {
    expect(() => encodeItemCertificate({ ...S18_FIELDS, itemId: 'x1' })).toThrow(
      CertificateFormatError,
    );
    expect(() => encodeItemCertificate({ ...S18_FIELDS, paintseed: -1 })).toThrow(
      CertificateFormatError,
    );
    expect(() => encodeItemCertificate({ ...S18_FIELDS, paintwearBits: 2 ** 32 })).toThrow(
      CertificateFormatError,
    );
  });
});

describe('decodeItemCertificate — malformed input is refused, never guessed', () => {
  it.each([
    ['odd length', S18.slice(1)],
    ['not hex', S18.replace(/^01/, 'ZZ')],
    ['too short', '0101'],
    ['plain[0] not zero (wrong key byte)', '02' + S18.slice(2)],
    // Cut inside the itemid varint (its last byte still has the continuation bit).
    ['truncated protobuf', S18.slice(0, 12) + '00000000'],
  ])('%s', (_name, hex) => {
    expect(() => decodeItemCertificate(hex)).toThrow(CertificateFormatError);
  });
});
