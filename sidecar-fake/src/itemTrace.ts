import crypto from 'crypto';
import {
  encodeItemCertificate,
  float32Bits,
  float32FromBits,
  type CertificateSticker,
} from './itemCertificate.js';

/**
 * T172g — an item's trace in the fake: the certificate fields that do NOT change
 * when the item is traded (contract §6 "İz": defindex + paintindex + paintwear
 * bits + paintseed, plus stickers / keychains). The item id is not part of it —
 * it is the asset id, re-encoded into the certificate on every trade.
 *
 * rarity / quality / origin / inventory are carried only so the certificate
 * looks like a real one; the backend's trace ignores them.
 */
export interface ItemTrace {
  defindex: number;
  paintindex: number;
  paintwearBits: number;
  paintseed: number;
  rarity?: number;
  quality?: number;
  origin?: number;
  inventory?: number;
  stickers?: CertificateSticker[];
  keychains?: CertificateSticker[];
}

/** One asset property in the real service's shape (07 §6.1 / contract §2). */
export interface TraceAssetProperty {
  propertyId: number;
  name: string;
  intValue?: string;
  floatValue?: string;
  stringValue?: string;
}

export const PATTERN_PROPERTY_ID = 1;
export const WEAR_PROPERTY_ID = 2;
export const CERTIFICATE_PROPERTY_ID = 6;
export const TRACE_PROPERTY_IDS: readonly number[] = [
  PATTERN_PROPERTY_ID,
  WEAR_PROPERTY_ID,
  CERTIFICATE_PROPERTY_ID,
];

/** Float range per exterior name; anything else draws from [0, 1). */
const WEAR_RANGES: Readonly<Record<string, [number, number]>> = {
  'Factory New': [0.0, 0.07],
  'Minimal Wear': [0.07, 0.15],
  'Field-Tested': [0.15, 0.38],
  'Well-Worn': [0.38, 0.45],
  'Battle-Scarred': [0.45, 1.0],
};

export function wearRangeFor(exterior: string): [number, number] {
  return WEAR_RANGES[exterior] ?? [0, 1];
}

/** Defaults of the non-trace certificate fields (the real S18 sample's quality / inventory). */
const DEFAULT_QUALITY = 4;
const DEFAULT_RARITY = 3;
const DEFAULT_ORIGIN = 8;
const DEFAULT_INVENTORY = 3221225475;

/**
 * A deterministic trace for an item first seen under `seedAssetId`. Different
 * asset ids give different pattern / wear (so two seeded copies of one class are
 * two different items, as on Steam); the same asset id always gives the same
 * trace. `defindex` / `paintindex` come from the catalog when it knows the skin,
 * otherwise from the hash.
 */
export function deriveTrace(
  seedAssetId: string,
  opts: { defindex?: number; paintindex?: number; wearRange?: [number, number] } = {},
): ItemTrace {
  const h = crypto.createHash('sha256').update(`trace:${seedAssetId}`).digest();
  const [lo, hi] = opts.wearRange ?? [0, 1];
  const wear = lo + (h.readUInt32BE(2) / 0xffffffff) * (hi - lo);
  return {
    defindex: opts.defindex ?? 1 + (h[6] % 64),
    paintindex: opts.paintindex ?? 1 + (h.readUInt16BE(7) % 1000),
    paintwearBits: float32Bits(Math.min(wear, hi)),
    paintseed: h.readUInt16BE(0) % 1001,
    rarity: DEFAULT_RARITY,
    quality: DEFAULT_QUALITY,
    origin: DEFAULT_ORIGIN,
    inventory: DEFAULT_INVENTORY,
  };
}

/** The certificate hex for `trace` attached to `assetId`. */
export function certificateFor(trace: ItemTrace, assetId: string): string {
  return encodeItemCertificate({
    itemId: assetId,
    defindex: trace.defindex,
    paintindex: trace.paintindex,
    rarity: trace.rarity,
    quality: trace.quality,
    paintwearBits: trace.paintwearBits,
    paintseed: trace.paintseed,
    stickers: trace.stickers,
    inventory: trace.inventory,
    origin: trace.origin,
    keychains: trace.keychains,
  });
}

/**
 * Asset properties 1 (pattern), 2 (wear) and 6 (certificate) for `trace` under
 * `assetId`. The wear text is the float32 rounded to 6 decimals — the way the
 * real `float_value` arrived (0.138680) — and is NOT the trace: the bits are.
 */
export function traceProperties(trace: ItemTrace, assetId: string): TraceAssetProperty[] {
  return [
    {
      propertyId: PATTERN_PROPERTY_ID,
      name: 'Pattern Template',
      intValue: String(trace.paintseed),
    },
    {
      propertyId: WEAR_PROPERTY_ID,
      name: 'Wear Rating',
      floatValue: float32FromBits(trace.paintwearBits).toFixed(6),
    },
    {
      propertyId: CERTIFICATE_PROPERTY_ID,
      name: 'Item Certificate',
      stringValue: certificateFor(trace, assetId),
    },
  ];
}

/** Two traces are the same item identity (stickers / keychains included). */
export function sameTrace(a: ItemTrace, b: ItemTrace): boolean {
  const stickers = (s?: CertificateSticker[]) => JSON.stringify(s ?? []);
  return (
    a.defindex === b.defindex &&
    a.paintindex === b.paintindex &&
    a.paintwearBits === b.paintwearBits &&
    a.paintseed === b.paintseed &&
    stickers(a.stickers) === stickers(b.stickers) &&
    stickers(a.keychains) === stickers(b.keychains)
  );
}

export class TraceFormatError extends Error {}

function uint(name: string, value: unknown, required: boolean): number | undefined {
  if (value === undefined && !required) return undefined;
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 0 || value > 0xffffffff) {
    throw new TraceFormatError(`trace.${name} must be an unsigned 32-bit integer`);
  }
  return value;
}

const STICKER_KEYS = [
  'slot',
  'stickerId',
  'wearBits',
  'offsetXBits',
  'offsetYBits',
  'offsetZBits',
  'pattern',
] as const;
const TRACE_KEYS = [
  'defindex',
  'paintindex',
  'paintwearBits',
  'paintseed',
  'rarity',
  'quality',
  'origin',
  'inventory',
  'stickers',
  'keychains',
] as const;

function parseStickers(name: string, value: unknown): CertificateSticker[] | undefined {
  if (value === undefined) return undefined;
  if (!Array.isArray(value)) throw new TraceFormatError(`trace.${name} must be an array`);
  return value.map((raw, i) => {
    if (raw === null || typeof raw !== 'object' || Array.isArray(raw)) {
      throw new TraceFormatError(`trace.${name}[${i}] must be an object`);
    }
    const s = raw as Record<string, unknown>;
    for (const key of Object.keys(s)) {
      if (!(STICKER_KEYS as readonly string[]).includes(key)) {
        throw new TraceFormatError(`unknown field trace.${name}[${i}].${key}`);
      }
    }
    const out: CertificateSticker = { stickerId: uint(`${name}.stickerId`, s.stickerId, true)! };
    for (const key of STICKER_KEYS) {
      if (key === 'stickerId') continue;
      const v = uint(`${name}.${key}`, s[key], false);
      if (v !== undefined) out[key] = v;
    }
    return out;
  });
}

/** Validate a trace from a control request or a state file (allow-list, like resolveItem). */
export function parseTrace(value: unknown): ItemTrace {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) {
    throw new TraceFormatError('trace must be an object');
  }
  const t = value as Record<string, unknown>;
  for (const key of Object.keys(t)) {
    if (!(TRACE_KEYS as readonly string[]).includes(key)) {
      throw new TraceFormatError(`unknown trace field '${key}' (known: ${TRACE_KEYS.join(', ')})`);
    }
  }
  const trace: ItemTrace = {
    defindex: uint('defindex', t.defindex, true)!,
    paintindex: uint('paintindex', t.paintindex, true)!,
    paintwearBits: uint('paintwearBits', t.paintwearBits, true)!,
    paintseed: uint('paintseed', t.paintseed, true)!,
  };
  for (const key of ['rarity', 'quality', 'origin', 'inventory'] as const) {
    const v = uint(key, t[key], false);
    if (v !== undefined) trace[key] = v;
  }
  const stickers = parseStickers('stickers', t.stickers);
  if (stickers !== undefined) trace.stickers = stickers;
  const keychains = parseStickers('keychains', t.keychains);
  if (keychains !== undefined) trace.keychains = keychains;
  return trace;
}

export function copyTrace(trace: ItemTrace): ItemTrace {
  const out: ItemTrace = { ...trace };
  if (trace.stickers) out.stickers = trace.stickers.map((s) => ({ ...s }));
  if (trace.keychains) out.keychains = trace.keychains.map((s) => ({ ...s }));
  return out;
}
