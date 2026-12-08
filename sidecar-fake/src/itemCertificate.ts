import crypto from 'crypto';

/**
 * T172g — the "Item Certificate" (asset property 6) codec, contract §6
 * (`T172g_SIDECAR_SOZLESME.md`).
 *
 * Layout: upper-case hex. byte[0] is the XOR key k; every byte (including
 * byte[0]) is `plain[i] ^ k`; plain[0] = 0; plain[1 .. n-5] is a
 * `CEconItemPreviewDataBlock` protobuf; the last 4 bytes are a checksum whose
 * formula is NOT known (three real samples did not reveal it) — the backend
 * does not check it, so the encoder fills it with the big-endian crc32 of the
 * plain bytes before it.
 *
 * Fields (all varint unless noted): 2 itemid (= the asset id the certificate is
 * attached to — re-encoded on every trade), 3 defindex, 4 paintindex, 5 rarity,
 * 6 quality, 7 paintwear (the uint32 bits of a float32), 8 paintseed,
 * 12 stickers and 20 keychains (length-delimited Sticker messages), 13
 * inventory, 14 origin. Sticker: 1 slot, 2 sticker_id, 3 wear (fixed32 float),
 * 7/8/9 offset_x/y/z (fixed32 float), 10 pattern. Fixed32 floats are carried as
 * their uint32 bits so a round trip is bit-exact.
 *
 * The encoder writes fields in field-number order — the order of the real
 * sample (2, 3, 4, 5, 6, 7, 8, 13, 14) — so the same fields give the same
 * protobuf bytes as the real certificate (itemCertificate.test.ts).
 */

export interface CertificateSticker {
  slot?: number;
  stickerId: number;
  wearBits?: number;
  offsetXBits?: number;
  offsetYBits?: number;
  offsetZBits?: number;
  pattern?: number;
}

export interface CertificateFields {
  /** Decimal asset id (up to 64 bits). */
  itemId: string;
  defindex?: number;
  paintindex?: number;
  rarity?: number;
  quality?: number;
  paintwearBits?: number;
  paintseed?: number;
  stickers?: CertificateSticker[];
  inventory?: number;
  origin?: number;
  keychains?: CertificateSticker[];
}

export interface DecodedCertificate {
  key: number;
  fields: CertificateFields;
  /** plain[1 .. n-5] — the protobuf, without key byte and checksum. */
  protobuf: Buffer;
  /** The last 4 bytes as they were XOR-ed back (not verified). */
  checksum: Buffer;
}

export class CertificateFormatError extends Error {}

const WIRE_VARINT = 0;
const WIRE_FIXED64 = 1;
const WIRE_LENGTH = 2;
const WIRE_FIXED32 = 5;

const UINT32_MAX = 0xffffffff;

// ---------------------------------------------------------------------------
// Encoding
// ---------------------------------------------------------------------------

function varint(value: bigint): number[] {
  if (value < 0n) throw new CertificateFormatError('varint must not be negative');
  const out: number[] = [];
  let v = value;
  do {
    let byte = Number(v & 0x7fn);
    v >>= 7n;
    if (v > 0n) byte |= 0x80;
    out.push(byte);
  } while (v > 0n);
  return out;
}

function tag(field: number, wire: number): number[] {
  return varint(BigInt((field << 3) | wire));
}

function uint32(name: string, value: number): bigint {
  if (!Number.isInteger(value) || value < 0 || value > UINT32_MAX) {
    throw new CertificateFormatError(`${name} must be an unsigned 32-bit integer, got ${value}`);
  }
  return BigInt(value);
}

function fixed32(name: string, value: number): number[] {
  const n = Number(uint32(name, value));
  return [n & 0xff, (n >>> 8) & 0xff, (n >>> 16) & 0xff, (n >>> 24) & 0xff];
}

function encodeSticker(s: CertificateSticker): number[] {
  const out: number[] = [];
  if (s.slot !== undefined) out.push(...tag(1, WIRE_VARINT), ...varint(uint32('slot', s.slot)));
  out.push(...tag(2, WIRE_VARINT), ...varint(uint32('stickerId', s.stickerId)));
  if (s.wearBits !== undefined) out.push(...tag(3, WIRE_FIXED32), ...fixed32('wear', s.wearBits));
  if (s.offsetXBits !== undefined) {
    out.push(...tag(7, WIRE_FIXED32), ...fixed32('offsetX', s.offsetXBits));
  }
  if (s.offsetYBits !== undefined) {
    out.push(...tag(8, WIRE_FIXED32), ...fixed32('offsetY', s.offsetYBits));
  }
  if (s.offsetZBits !== undefined) {
    out.push(...tag(9, WIRE_FIXED32), ...fixed32('offsetZ', s.offsetZBits));
  }
  if (s.pattern !== undefined) {
    out.push(...tag(10, WIRE_VARINT), ...varint(uint32('pattern', s.pattern)));
  }
  return out;
}

/** The `CEconItemPreviewDataBlock` protobuf for these fields (no key, no checksum). */
export function encodePreviewProtobuf(fields: CertificateFields): Buffer {
  if (!/^[0-9]{1,20}$/.test(fields.itemId)) {
    throw new CertificateFormatError(`itemId must be a decimal asset id, got '${fields.itemId}'`);
  }
  const itemId = BigInt(fields.itemId);
  if (itemId > 0xffffffffffffffffn) throw new CertificateFormatError('itemId exceeds 64 bits');

  const out: number[] = [...tag(2, WIRE_VARINT), ...varint(itemId)];
  const scalar = (field: number, name: string, value: number | undefined) => {
    if (value !== undefined) out.push(...tag(field, WIRE_VARINT), ...varint(uint32(name, value)));
  };
  scalar(3, 'defindex', fields.defindex);
  scalar(4, 'paintindex', fields.paintindex);
  scalar(5, 'rarity', fields.rarity);
  scalar(6, 'quality', fields.quality);
  scalar(7, 'paintwearBits', fields.paintwearBits);
  scalar(8, 'paintseed', fields.paintseed);
  for (const s of fields.stickers ?? []) {
    const body = encodeSticker(s);
    out.push(...tag(12, WIRE_LENGTH), ...varint(BigInt(body.length)), ...body);
  }
  scalar(13, 'inventory', fields.inventory);
  scalar(14, 'origin', fields.origin);
  for (const k of fields.keychains ?? []) {
    const body = encodeSticker(k);
    out.push(...tag(20, WIRE_LENGTH), ...varint(BigInt(body.length)), ...body);
  }
  return Buffer.from(out);
}

let crcTable: Uint32Array | null = null;

/** Plain IEEE crc32 (the fake's checksum filler; the real formula is unknown). */
export function crc32(bytes: Buffer): number {
  if (crcTable === null) {
    crcTable = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
      let c = n;
      for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
      crcTable[n] = c >>> 0;
    }
  }
  let crc = 0xffffffff;
  for (const b of bytes) crc = crcTable[(crc ^ b) & 0xff] ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

/** A deterministic XOR key for an asset id (so a re-read gives the same hex). */
export function certificateKeyFor(itemId: string): number {
  return crypto.createHash('sha256').update(`cert-key:${itemId}`).digest()[0];
}

/** Encode a certificate. `key` defaults to {@link certificateKeyFor}(itemId). */
export function encodeItemCertificate(fields: CertificateFields, key?: number): string {
  const k = key ?? certificateKeyFor(fields.itemId);
  if (!Number.isInteger(k) || k < 0 || k > 0xff) {
    throw new CertificateFormatError(`key must be a byte, got ${k}`);
  }
  const proto = encodePreviewProtobuf(fields);
  const body = Buffer.concat([Buffer.from([0]), proto]);
  const checksum = Buffer.alloc(4);
  checksum.writeUInt32BE(crc32(body), 0);
  const plain = Buffer.concat([body, checksum]);
  const out = Buffer.alloc(plain.length);
  for (let i = 0; i < plain.length; i++) out[i] = plain[i] ^ k;
  return out.toString('hex').toUpperCase();
}

// ---------------------------------------------------------------------------
// Decoding (the fake's own check of its encoder against real samples)
// ---------------------------------------------------------------------------

class Reader {
  pos = 0;
  constructor(private readonly buf: Buffer) {}

  get done(): boolean {
    return this.pos >= this.buf.length;
  }

  varint(): bigint {
    let result = 0n;
    let shift = 0n;
    for (;;) {
      if (this.pos >= this.buf.length) throw new CertificateFormatError('truncated varint');
      const byte = this.buf[this.pos++];
      result |= BigInt(byte & 0x7f) << shift;
      if ((byte & 0x80) === 0) return result;
      shift += 7n;
      if (shift > 63n) throw new CertificateFormatError('varint longer than 64 bits');
    }
  }

  bytes(n: number): Buffer {
    if (this.pos + n > this.buf.length) throw new CertificateFormatError('truncated field');
    const out = this.buf.subarray(this.pos, this.pos + n);
    this.pos += n;
    return out;
  }

  fixed32(): number {
    return this.bytes(4).readUInt32LE(0);
  }

  skip(wire: number): void {
    if (wire === WIRE_VARINT) this.varint();
    else if (wire === WIRE_FIXED64) this.bytes(8);
    else if (wire === WIRE_LENGTH) this.bytes(Number(this.varint()));
    else if (wire === WIRE_FIXED32) this.bytes(4);
    else throw new CertificateFormatError(`unsupported wire type ${wire}`);
  }
}

function toUint32(name: string, v: bigint): number {
  if (v > BigInt(UINT32_MAX)) throw new CertificateFormatError(`${name} exceeds 32 bits`);
  return Number(v);
}

function expectWire(field: number, wire: number, expected: number): void {
  if (wire !== expected) {
    throw new CertificateFormatError(`field ${field} has wire type ${wire}, expected ${expected}`);
  }
}

function decodeSticker(buf: Buffer): CertificateSticker {
  const r = new Reader(buf);
  const s: Partial<CertificateSticker> = {};
  while (!r.done) {
    const t = Number(r.varint());
    const field = t >>> 3;
    const wire = t & 7;
    switch (field) {
      case 1:
        expectWire(field, wire, WIRE_VARINT);
        s.slot = toUint32('slot', r.varint());
        break;
      case 2:
        expectWire(field, wire, WIRE_VARINT);
        s.stickerId = toUint32('stickerId', r.varint());
        break;
      case 3:
        expectWire(field, wire, WIRE_FIXED32);
        s.wearBits = r.fixed32();
        break;
      case 7:
        expectWire(field, wire, WIRE_FIXED32);
        s.offsetXBits = r.fixed32();
        break;
      case 8:
        expectWire(field, wire, WIRE_FIXED32);
        s.offsetYBits = r.fixed32();
        break;
      case 9:
        expectWire(field, wire, WIRE_FIXED32);
        s.offsetZBits = r.fixed32();
        break;
      case 10:
        expectWire(field, wire, WIRE_VARINT);
        s.pattern = toUint32('pattern', r.varint());
        break;
      default:
        r.skip(wire);
    }
  }
  if (s.stickerId === undefined) throw new CertificateFormatError('sticker without sticker_id');
  return s as CertificateSticker;
}

/** Parse a `CEconItemPreviewDataBlock` protobuf. Unknown fields are skipped. */
export function decodePreviewProtobuf(proto: Buffer): CertificateFields {
  const r = new Reader(proto);
  let itemId: string | undefined;
  const f: Omit<CertificateFields, 'itemId'> = {};
  while (!r.done) {
    const t = Number(r.varint());
    const field = t >>> 3;
    const wire = t & 7;
    const scalar = (name: keyof Omit<CertificateFields, 'itemId' | 'stickers' | 'keychains'>) => {
      expectWire(field, wire, WIRE_VARINT);
      f[name] = toUint32(name, r.varint());
    };
    switch (field) {
      case 2:
        expectWire(field, wire, WIRE_VARINT);
        itemId = r.varint().toString();
        break;
      case 3:
        scalar('defindex');
        break;
      case 4:
        scalar('paintindex');
        break;
      case 5:
        scalar('rarity');
        break;
      case 6:
        scalar('quality');
        break;
      case 7:
        scalar('paintwearBits');
        break;
      case 8:
        scalar('paintseed');
        break;
      case 13:
        scalar('inventory');
        break;
      case 14:
        scalar('origin');
        break;
      case 12:
      case 20: {
        expectWire(field, wire, WIRE_LENGTH);
        const sticker = decodeSticker(r.bytes(Number(r.varint())));
        const key = field === 12 ? 'stickers' : 'keychains';
        f[key] = [...(f[key] ?? []), sticker];
        break;
      }
      default:
        r.skip(wire);
    }
  }
  if (itemId === undefined) throw new CertificateFormatError('certificate has no itemid');
  return { itemId, ...f };
}

/** Decode a certificate hex. Throws {@link CertificateFormatError} on any malformed input. */
export function decodeItemCertificate(hex: string): DecodedCertificate {
  if (!/^[0-9A-Fa-f]+$/.test(hex) || hex.length % 2 !== 0) {
    throw new CertificateFormatError('certificate is not an even-length hex string');
  }
  const raw = Buffer.from(hex, 'hex');
  if (raw.length < 6) throw new CertificateFormatError('certificate too short');
  const key = raw[0];
  const plain = Buffer.alloc(raw.length);
  for (let i = 0; i < raw.length; i++) plain[i] = raw[i] ^ key;
  if (plain[0] !== 0) throw new CertificateFormatError('first plain byte is not 0');
  const protobuf = Buffer.from(plain.subarray(1, plain.length - 4));
  const checksum = Buffer.from(plain.subarray(plain.length - 4));
  return { key, fields: decodePreviewProtobuf(protobuf), protobuf, checksum };
}

// ---------------------------------------------------------------------------
// float32 helpers
// ---------------------------------------------------------------------------

/** The uint32 bits of `value` rounded to float32. */
export function float32Bits(value: number): number {
  const b = Buffer.alloc(4);
  b.writeFloatBE(value, 0);
  return b.readUInt32BE(0);
}

/** The float32 a uint32 bit pattern stands for. */
export function float32FromBits(bits: number): number {
  const b = Buffer.alloc(4);
  b.writeUInt32BE(bits >>> 0, 0);
  return b.readFloatBE(0);
}
