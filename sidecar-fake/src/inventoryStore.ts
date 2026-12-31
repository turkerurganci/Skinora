import { fakeAssetId } from './ids.js';
import {
  CERTIFICATE_PROPERTY_ID,
  TRACE_PROPERTY_IDS,
  TraceFormatError,
  copyTrace,
  deriveTrace,
  parseTrace,
  traceProperties,
  wearRangeFor,
  type ItemTrace,
} from './itemTrace.js';
import {
  PartnerStateError,
  TRADE_TOKEN_REGEX,
  exportPartnerState,
  isLinkInvalid,
  isPartnerUnavailable,
  isPlatformSessionDown,
  isRateLimited,
  prepareImportPartnerState,
  resetPartnerState,
  type PartnerStateSnapshot,
} from './partnerState.js';

/**
 * Drivable Steam inventory + trade-hold state (T137).
 *
 * The fake used to answer `GET /api/inventory/:steamId` with ONE constant list
 * regardless of the steamId, so the seller and the buyer saw the same items.
 * P2P delivery is inferred from exactly that difference — the asset leaves the
 * seller and a copy of its class appears at the buyer (02 §9.2, 06 §3.5) — so a
 * steamId-blind inventory cannot simulate a delivery at all, only a permanent
 * "nothing changed".
 *
 * This module gives every steamId its own holdings and lets a test drive them:
 * seed an inventory, move an asset from one inventory to another (the P2P trade
 * the platform is not a party to), or make a profile unreadable. Both Express
 * surfaces run in one process (`index.ts`), so this module-level state is
 * shared between the backend-facing routes (5100) and the control surface
 * (5200) — the same arrangement the retired trade-accept control used.
 *
 * T172g — Steam Trade Protection IS modelled now: an item that arrives in a
 * trade is protected for `protectionDays` (default 7). A protected item is
 * neither listed nor counted by `/api/inventory` (the public inventory — the
 * real Steam behaviour behind the S18 failure), appears in context 16 of the
 * platform account's partner-inventory read, cannot be transferred again, and
 * falls into context 2 by itself when its time passes. Every traceable item
 * carries a trace (itemTrace.ts) and a certificate re-encoded with its asset
 * id on every trade.
 */

/**
 * 08 §2.3 readability. T172d added `NO_INVENTORY` — the real service's 404
 * branch (Steam 401: the account has no CS2 inventory), which the backend
 * reads as `InventoryNotFound` only when the body says so.
 *
 * `NOT_COMPLETE`: Steam states one item more than it sends (08 §11.2). P2P gets
 * the 503 of `UNAVAILABLE`; a marketplace read gets the list with
 * `complete: false`. Unlike the real service this one does not ask how much is
 * missing, so it can be driven with a handful of items.
 */
export type InventoryVisibility =
  | 'PUBLIC'
  | 'PRIVATE'
  | 'UNAVAILABLE'
  | 'NO_INVENTORY'
  | 'NOT_COMPLETE';

const VISIBILITIES: readonly InventoryVisibility[] = [
  'PUBLIC',
  'PRIVATE',
  'UNAVAILABLE',
  'NO_INVENTORY',
  'NOT_COMPLETE',
];

/** T172d — one float / pattern entry, the real service's `AssetProperty` shape. */
export interface FakeAssetProperty {
  propertyId: number;
  name: string;
  intValue?: string;
  floatValue?: string;
  stringValue?: string;
}

/** One inventory item in the wire shape the backend parses (07 §6.1). */
export interface FakeInventoryItem {
  assetId: string;
  classId: string;
  instanceId: string;
  name: string;
  marketHashName: string;
  type: string;
  exterior: string;
  iconUrl: string;
  tradable: boolean;
  marketable: boolean;
  /** T172d — optional; absent means "not reported", as on the real service. */
  assetProperties?: FakeAssetProperty[];
  /**
   * T172g — the item's identity in the certificate (never on the wire). Absent
   * only when `traceable` is false; a traceable item without one gets a
   * deterministic trace derived from its first asset id.
   */
  trace?: ItemTrace;
  /** T172g — `false` = an item with no certificate ("izsiz eşya"). Stored only when false. */
  traceable?: boolean;
  /** T172g — ISO time until which the item is trade protected (context 16). */
  protectedUntil?: string;
}

/** T172g — trade protection the receiver of a trade gets unless told otherwise. */
export const DEFAULT_PROTECTION_DAYS = 7;

/** T172g — the real skins behind the e2e catalog (defindex / paintindex). */
const CATALOG_SKINS: Readonly<Record<string, { defindex: number; paintindex: number }>> = {
  AK47_REDLINE: { defindex: 7, paintindex: 282 },
  AWP_ASIIMOV: { defindex: 9, paintindex: 279 },
};

/** Fields kept off the wire: the fake's own bookkeeping. */
const INTERNAL_FIELDS = ['trace', 'traceable', 'protectedUntil'] as const;

/**
 * Named item templates. A test seeds `{ catalog: 'AK47_REDLINE' }` instead of
 * repeating ten fields, and the two entries keep the asset/class ids the
 * pre-T137 constant inventory used so existing seeds stay recognizable.
 *
 * Both are tradable + marketable so the create-flow eligibility checks pass.
 */
export const ITEM_CATALOG: Readonly<Record<string, FakeInventoryItem>> = {
  AK47_REDLINE: {
    assetId: '11111111001',
    classId: '310776767',
    instanceId: '302028390',
    name: 'AK-47 | Redline (Field-Tested)',
    marketHashName: 'AK-47 | Redline (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    iconUrl: '',
    tradable: true,
    marketable: true,
  },
  AWP_ASIIMOV: {
    assetId: '11111111002',
    classId: '310777458',
    instanceId: '302028390',
    name: 'AWP | Asiimov (Field-Tested)',
    marketHashName: 'AWP | Asiimov (Field-Tested)',
    type: 'Sniper Rifle',
    exterior: 'Field-Tested',
    iconUrl: '',
    tradable: true,
    marketable: true,
  },
};

/** Every field a spec may set — the allow-list `resolveItem` copies through. */
const ITEM_FIELDS: readonly (keyof FakeInventoryItem)[] = [
  'assetId',
  'classId',
  'instanceId',
  'name',
  'marketHashName',
  'type',
  'exterior',
  'iconUrl',
  'tradable',
  'marketable',
  'assetProperties',
  'trace',
  'traceable',
  'protectedUntil',
];

/**
 * What a test may send per item: a catalog name, explicit fields, or both.
 * T172g — `twinOf: <assetId>` copies the trace of an item already in the store
 * (or earlier in the same list): a second item with the SAME trace (ikiz iz).
 */
export interface InventoryItemSpec extends Partial<FakeInventoryItem> {
  catalog?: string;
  twinOf?: string;
}

export interface InventoryEntry {
  visibility: InventoryVisibility;
  items: FakeInventoryItem[];
}

export interface TradeHoldState {
  /** Mobile-authenticator flag (08 §2.2) — NOT the hold flag. */
  active: boolean;
  escrowEndDurationSeconds: number;
}

/**
 * Steam "limited account" state (08 §2.2a) — a THIRD, independent condition.
 *
 * Deliberately not folded into {@link TradeHoldState}: a limited account also
 * reports `escrowEndDurationSeconds: 0`, so the two must be drivable apart or
 * the e2e suite cannot reproduce the 2026-09-02 rehearsal failure at all.
 */
export interface LimitedAccountState {
  limited: boolean;
}

/**
 * An inventory nobody has driven. Readable and EMPTY, never "the default two
 * items": a steamId the test never seeded holds nothing, and answering with
 * items instead would hand every buyer a copy of the skin they are waiting for
 * — silently destroying the very baseline the delivery check measures against
 * (owner decision, T137).
 */
const DEFAULT_ENTRY: InventoryEntry = { visibility: 'PUBLIC', items: [] };

/** MA verified, no Steam escrow hold — the pre-T137 constant, now per-steamId. */
export const DEFAULT_TRADE_HOLD: TradeHoldState = { active: true, escrowEndDurationSeconds: 0 };

/**
 * Not limited — a steamId nobody drove can trade (08 §2.2a).
 *
 * The default has to be the PERMISSIVE one here even though the real gate is
 * fail-closed: every existing scenario predates this check and none of them
 * seeds it. Defaulting to `limited: true` would block all ten suites at the
 * accept step. The fail-closed branch is exercised by driving it explicitly.
 */
export const DEFAULT_LIMITED_ACCOUNT: LimitedAccountState = { limited: false };

const inventories = new Map<string, InventoryEntry>();
const tradeHolds = new Map<string, TradeHoldState>();
const limitedAccounts = new Map<string, LimitedAccountState>();

/** Raised for a malformed control-surface request (mapped to HTTP 400). */
export class InventoryControlError extends Error {}

function copyItem(item: FakeInventoryItem): FakeInventoryItem {
  const copy = { ...item };
  if (item.assetProperties) copy.assetProperties = item.assetProperties.map((p) => ({ ...p }));
  if (item.trace) copy.trace = copyTrace(item.trace);
  return copy;
}

/** T172g — true while the item is trade protected at `now`. */
export function isProtected(item: FakeInventoryItem, now: Date = new Date()): boolean {
  return item.protectedUntil !== undefined && Date.parse(item.protectedUntil) > now.getTime();
}

/** The item as the backend sees it: no trace, no protection bookkeeping. */
export function toWireItem(item: FakeInventoryItem): FakeInventoryItem {
  const out = copyItem(item);
  for (const key of INTERNAL_FIELDS) delete out[key];
  return out;
}

/**
 * T172g — (re)build properties 1 / 2 / 6 from the item's trace under its
 * CURRENT asset id. Other explicit properties are kept. A non-traceable item
 * loses only the certificate (6).
 */
function withTraceProperties(item: FakeInventoryItem): FakeInventoryItem {
  if (!item.trace) {
    if (item.assetProperties) {
      item.assetProperties = item.assetProperties.filter(
        (p) => p.propertyId !== CERTIFICATE_PROPERTY_ID,
      );
    }
    return item;
  }
  const others = (item.assetProperties ?? []).filter(
    (p) => !TRACE_PROPERTY_IDS.includes(p.propertyId),
  );
  item.assetProperties = [...traceProperties(item.trace, item.assetId), ...others];
  return item;
}

/** Find a stored item by asset id in any inventory (twin lookup). */
function findStoredItem(assetId: string): FakeInventoryItem | undefined {
  for (const entry of inventories.values()) {
    const found = entry.items.find((it) => it.assetId === assetId);
    if (found) return found;
  }
  return undefined;
}

function copyEntry(entry: InventoryEntry): InventoryEntry {
  return { visibility: entry.visibility, items: entry.items.map(copyItem) };
}

function parseVisibility(value: unknown): InventoryVisibility {
  if (typeof value !== 'string') {
    throw new InventoryControlError('visibility must be a string');
  }
  const upper = value.trim().toUpperCase() as InventoryVisibility;
  if (!VISIBILITIES.includes(upper)) {
    throw new InventoryControlError(
      `unknown visibility '${value}' (expected ${VISIBILITIES.join(' / ')})`,
    );
  }
  return upper;
}

/**
 * Resolve one spec into a full item. A `catalog` name supplies the base and any
 * explicit field overrides it, so `{ catalog: 'AK47_REDLINE', assetId: 'X' }`
 * is a second copy of the same class — the shape 06 §3.5 counts.
 */
export function resolveItem(
  spec: InventoryItemSpec,
  findTwin: (assetId: string) => FakeInventoryItem | undefined = findStoredItem,
): FakeInventoryItem {
  if (spec === null || typeof spec !== 'object') {
    throw new InventoryControlError('each item must be an object');
  }
  const { catalog, twinOf, ...overrides } = spec;
  let base: FakeInventoryItem;
  if (catalog === undefined) {
    base = {
      assetId: '',
      classId: '',
      instanceId: '',
      name: '',
      marketHashName: '',
      type: '',
      exterior: '',
      iconUrl: '',
      tradable: true,
      marketable: true,
    };
  } else {
    const template = ITEM_CATALOG[catalog];
    if (!template) {
      throw new InventoryControlError(
        `unknown catalog item '${catalog}' (known: ${Object.keys(ITEM_CATALOG).join(', ')})`,
      );
    }
    base = copyItem(template);
  }

  // Copy field by field off a fixed allow-list rather than iterating the
  // caller's keys: an unknown key is a typo the test must hear about (a silently
  // ignored `assetid` would seed the wrong inventory and fail somewhere else
  // entirely), and iterating attacker-shaped keys is how `__proto__` ends up
  // assigned instead of a field.
  const item: FakeInventoryItem = { ...base };
  const target = item as unknown as Record<string, unknown>;
  for (const [key, value] of Object.entries(overrides)) {
    if (!ITEM_FIELDS.includes(key as keyof FakeInventoryItem)) {
      throw new InventoryControlError(
        `unknown item field '${key}' (known: ${ITEM_FIELDS.join(', ')}, catalog)`,
      );
    }
    if (value === undefined) continue;
    target[key] = value;
  }

  if (!item.assetId) {
    throw new InventoryControlError('assetId is required (no catalog default applied)');
  }
  if (!item.classId) {
    // The class is what a delivery delta is counted over (06 §3.5); an item
    // without one would be invisible to the very check this store exists for.
    throw new InventoryControlError(`item ${item.assetId} needs a classId`);
  }
  return finishTraceAndProtection(item, catalog, twinOf, findTwin);
}

/** T172g — validate / derive the trace and the protection time of a resolved item. */
function finishTraceAndProtection(
  item: FakeInventoryItem,
  catalog: string | undefined,
  twinOf: unknown,
  findTwin: (assetId: string) => FakeInventoryItem | undefined,
): FakeInventoryItem {
  if (item.traceable !== undefined && typeof item.traceable !== 'boolean') {
    throw new InventoryControlError(`item ${item.assetId}: traceable must be a boolean`);
  }
  if (item.protectedUntil !== undefined) {
    const at = typeof item.protectedUntil === 'string' ? Date.parse(item.protectedUntil) : NaN;
    if (!Number.isFinite(at)) {
      throw new InventoryControlError(`item ${item.assetId}: protectedUntil must be an ISO time`);
    }
    item.protectedUntil = new Date(at).toISOString();
  }

  if (item.traceable === false) {
    if (twinOf !== undefined || item.trace !== undefined) {
      throw new InventoryControlError(
        `item ${item.assetId}: traceable:false cannot carry a trace or twinOf`,
      );
    }
    delete item.trace;
    return withTraceProperties(item);
  }
  delete item.traceable;

  if (twinOf !== undefined) {
    if (typeof twinOf !== 'string' || twinOf === '') {
      throw new InventoryControlError(`item ${item.assetId}: twinOf must be an asset id`);
    }
    if (item.trace !== undefined) {
      throw new InventoryControlError(`item ${item.assetId}: give either trace or twinOf`);
    }
    const source = findTwin(twinOf);
    if (!source) throw new InventoryControlError(`twinOf: no item with asset id ${twinOf}`);
    if (!source.trace) {
      throw new InventoryControlError(`twinOf: item ${twinOf} has no trace (traceable:false)`);
    }
    item.trace = copyTrace(source.trace);
  } else if (item.trace !== undefined) {
    try {
      item.trace = parseTrace(item.trace);
    } catch (err) {
      if (err instanceof TraceFormatError) {
        throw new InventoryControlError(`item ${item.assetId}: ${err.message}`);
      }
      throw err;
    }
  } else {
    const skin = catalog === undefined ? undefined : CATALOG_SKINS[catalog];
    item.trace = deriveTrace(item.assetId, {
      defindex: skin?.defindex,
      paintindex: skin?.paintindex,
      wearRange: wearRangeFor(item.exterior),
    });
  }
  return withTraceProperties(item);
}

/** Resolve a list, letting `twinOf` also point at an earlier item of the same list. */
function resolveItems(specs: InventoryItemSpec[]): FakeInventoryItem[] {
  const out: FakeInventoryItem[] = [];
  const lookup = (assetId: string) =>
    out.find((it) => it.assetId === assetId) ?? findStoredItem(assetId);
  for (const spec of specs) out.push(resolveItem(spec, lookup));
  return out;
}

/** Seed (replace) one steamId's holdings and/or readability. */
export function setInventory(
  steamId: string,
  opts: { items?: unknown; visibility?: unknown } = {},
): InventoryEntry {
  if (!steamId) {
    throw new InventoryControlError('steamId is required');
  }
  const current = inventories.get(steamId) ?? DEFAULT_ENTRY;
  const visibility =
    opts.visibility === undefined ? current.visibility : parseVisibility(opts.visibility);

  let items = current.items.map(copyItem);
  if (opts.items !== undefined) {
    if (!Array.isArray(opts.items)) {
      throw new InventoryControlError('items must be an array');
    }
    items = resolveItems(opts.items as InventoryItemSpec[]);
    const seen = new Set<string>();
    for (const item of items) {
      if (seen.has(item.assetId)) {
        throw new InventoryControlError(`duplicate assetId ${item.assetId} in one inventory`);
      }
      seen.add(item.assetId);
    }
  }

  const entry: InventoryEntry = { visibility, items };
  inventories.set(steamId, entry);
  return copyEntry(entry);
}

/** Current holdings — an undriven steamId reads as PUBLIC and empty. */
export function getInventory(steamId: string): InventoryEntry {
  return copyEntry(inventories.get(steamId) ?? DEFAULT_ENTRY);
}

export type TradeResult =
  | { ok: true; newAssetId: string; item: FakeInventoryItem }
  | { ok: false; error: string };

/**
 * Move one asset between two inventories — the seller→buyer trade the platform
 * never sees (02 §2.1). The asset id ROTATES on arrival because Steam issues a
 * new one on every trade (06 §8.4); class and instance are preserved, which is
 * what makes the buyer-side class-count delta land while the seller-side lookup
 * of the ORIGINAL asset id correctly stops finding it.
 *
 * Visibility is untouched: whether an inventory can be read is a property of
 * the profile, not of the items in it, and a trade into a private profile is
 * exactly the case the delivery check has to stay honest about.
 */
export interface TradeOptions {
  newAssetId?: string;
  /** T172g — protection the RECEIVER gets; default {@link DEFAULT_PROTECTION_DAYS}, 0 = none. */
  protectionDays?: unknown;
  now?: Date;
}

function parseProtectionDays(value: unknown): number | string {
  if (value === undefined) return DEFAULT_PROTECTION_DAYS;
  if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
    return 'protectionDays must be a non-negative number (0 = no protection)';
  }
  return value;
}

/**
 * The asset move shared by a trade and a reversal. `protectedUntil` is what the
 * receiver's copy carries (undefined = unprotected); the certificate is
 * re-encoded with the new asset id, the trace stays.
 */
function moveAsset(
  fromSteamId: string,
  toSteamId: string,
  assetId: string,
  opts: {
    newAssetId?: string;
    protectedUntil?: string;
    allowProtected: boolean;
    now: Date;
  },
): TradeResult {
  if (!fromSteamId || !toSteamId || !assetId) {
    return { ok: false, error: 'fromSteamId, toSteamId and assetId are required' };
  }
  if (fromSteamId === toSteamId) {
    return { ok: false, error: 'fromSteamId and toSteamId must differ' };
  }

  const from = inventories.get(fromSteamId) ?? DEFAULT_ENTRY;
  const index = from.items.findIndex((it) => it.assetId === assetId);
  if (index < 0) {
    return { ok: false, error: `${fromSteamId} does not hold asset ${assetId}` };
  }
  const source = from.items[index];
  // Steam FAQ (Trade Protected Items, v13): a protected item "cannot be
  // consumed, modified, or transferred" until the 7 days pass — only a
  // reversal moves it.
  if (!opts.allowProtected && isProtected(source, opts.now)) {
    return {
      ok: false,
      error:
        `asset ${assetId} is trade protected until ${source.protectedUntil} and cannot be ` +
        `transferred (a reversal can return it; expire its protection first otherwise)`,
    };
  }

  // T172d — an explicit id is how the trial `reverse` command returns an item
  // to the seller under its ORIGINAL asset id (the settlement check's reversal
  // signature). It must not collide with anything the receiver already holds.
  const to = inventories.get(toSteamId) ?? DEFAULT_ENTRY;
  const newAssetId =
    opts.newAssetId ?? fakeAssetId(`trade:${fromSteamId}->${toSteamId}:${assetId}`);
  if (opts.newAssetId !== undefined && to.items.some((it) => it.assetId === opts.newAssetId)) {
    return { ok: false, error: `${toSteamId} already holds asset ${opts.newAssetId}` };
  }

  const moved = copyItem(source);
  const remaining = from.items.filter((_, i) => i !== index);
  inventories.set(fromSteamId, { visibility: from.visibility, items: remaining });

  const arrived: FakeInventoryItem = { ...moved, assetId: newAssetId };
  delete arrived.protectedUntil;
  if (opts.protectedUntil !== undefined) arrived.protectedUntil = opts.protectedUntil;
  withTraceProperties(arrived);
  const toItems = to.items.filter((it) => it.assetId !== newAssetId).map(copyItem);
  toItems.push(arrived);
  inventories.set(toSteamId, { visibility: to.visibility, items: toItems });

  return { ok: true, newAssetId, item: copyItem(arrived) };
}

export function simulateTrade(
  fromSteamId: string,
  toSteamId: string,
  assetId: string,
  opts: TradeOptions = {},
): TradeResult {
  const now = opts.now ?? new Date();
  const days = parseProtectionDays(opts.protectionDays);
  if (typeof days === 'string') return { ok: false, error: days };
  return moveAsset(fromSteamId, toSteamId, assetId, {
    newAssetId: opts.newAssetId,
    protectedUntil:
      days > 0 ? new Date(now.getTime() + days * 24 * 60 * 60 * 1000).toISOString() : undefined,
    allowProtected: false,
    now,
  });
}

/** Which context a reversed item lands in on the SELLER's side (real behaviour not measured). */
export type SellerContext = 2 | 16;

/**
 * T172g — a trade reversal: the buyer's PROTECTED item returns to the seller
 * (Steam FAQ: only trade-protected trades can be reversed). On the seller's
 * side it lands in context 2 (default) or 16 — which one Steam uses is not
 * measured; with 16 it keeps the buyer copy's remaining protection window.
 * The certificate is re-encoded with the returned asset id.
 */
export function reverseTrade(
  buyerSteamId: string,
  sellerSteamId: string,
  buyerAssetId: string,
  opts: { newAssetId?: string; sellerContext?: unknown; now?: Date } = {},
): TradeResult {
  const now = opts.now ?? new Date();
  const context = opts.sellerContext ?? 2;
  if (context !== 2 && context !== 16) {
    return { ok: false, error: 'sellerContext must be 2 or 16' };
  }
  const held = (inventories.get(buyerSteamId) ?? DEFAULT_ENTRY).items.find(
    (it) => it.assetId === buyerAssetId,
  );
  if (held && !isProtected(held, now)) {
    return {
      ok: false,
      error:
        `asset ${buyerAssetId} is not trade protected — the trade can no longer be reversed ` +
        `(Steam FAQ: reversal only within the protection window)`,
    };
  }
  return moveAsset(buyerSteamId, sellerSteamId, buyerAssetId, {
    newAssetId: opts.newAssetId,
    protectedUntil: context === 16 ? held?.protectedUntil : undefined,
    allowProtected: true,
    now,
  });
}

/** T172g — end one item's protection now (context 16 → 2). */
export function expireProtection(
  steamId: string,
  assetId: string,
  now: Date = new Date(),
): FakeInventoryItem {
  if (!steamId || !assetId) throw new InventoryControlError('steamId and assetId are required');
  const entry = inventories.get(steamId) ?? DEFAULT_ENTRY;
  const item = entry.items.find((it) => it.assetId === assetId);
  if (!item) throw new InventoryControlError(`${steamId} does not hold asset ${assetId}`);
  if (!isProtected(item, now)) {
    throw new InventoryControlError(`asset ${assetId} is not trade protected`);
  }
  const items = entry.items.map((it) => {
    const copy = copyItem(it);
    if (copy.assetId === assetId) delete copy.protectedUntil;
    return copy;
  });
  inventories.set(steamId, { visibility: entry.visibility, items });
  return copyItem(items.find((it) => it.assetId === assetId)!);
}

/** Drive the 08 §2.2 MA/trade-hold probe for one steamId. */
export function setTradeHold(steamId: string, opts: Partial<TradeHoldState> = {}): TradeHoldState {
  if (!steamId) {
    throw new InventoryControlError('steamId is required');
  }
  const current = tradeHolds.get(steamId) ?? DEFAULT_TRADE_HOLD;
  const active = opts.active === undefined ? current.active : opts.active;
  if (typeof active !== 'boolean') {
    throw new InventoryControlError('active must be a boolean');
  }
  const seconds =
    opts.escrowEndDurationSeconds === undefined
      ? current.escrowEndDurationSeconds
      : opts.escrowEndDurationSeconds;
  if (typeof seconds !== 'number' || !Number.isFinite(seconds) || seconds < 0) {
    throw new InventoryControlError('escrowEndDurationSeconds must be a non-negative number');
  }
  const state: TradeHoldState = { active, escrowEndDurationSeconds: seconds };
  tradeHolds.set(steamId, state);
  return { ...state };
}

export function getTradeHold(steamId: string): TradeHoldState {
  return { ...(tradeHolds.get(steamId) ?? DEFAULT_TRADE_HOLD) };
}

/** Drive the 08 §2.2a limited-account probe for one steamId. */
export function setLimitedAccount(
  steamId: string,
  opts: Partial<LimitedAccountState> = {},
): LimitedAccountState {
  if (!steamId) {
    throw new InventoryControlError('steamId is required');
  }
  const current = limitedAccounts.get(steamId) ?? DEFAULT_LIMITED_ACCOUNT;
  const limited = opts.limited === undefined ? current.limited : opts.limited;
  if (typeof limited !== 'boolean') {
    throw new InventoryControlError('limited must be a boolean');
  }
  const state: LimitedAccountState = { limited };
  limitedAccounts.set(steamId, state);
  return { ...state };
}

export function getLimitedAccount(steamId: string): LimitedAccountState {
  return { ...(limitedAccounts.get(steamId) ?? DEFAULT_LIMITED_ACCOUNT) };
}

/**
 * Drop every driven inventory, trade hold and limited flag — the between-scenario
 * reset. T172g: and the partner-read levers (invalid links, unavailable
 * partners, rate limit, platform session).
 */
export function resetSteamState(): void {
  inventories.clear();
  tradeHolds.clear();
  limitedAccounts.clear();
  resetPartnerState();
}

/**
 * T172d — the whole driven state as plain JSON (the trial mode persists it).
 * T172g — items carry `trace` / `traceable` / `protectedUntil`, and the
 * partner-read state rides along (PartnerStateSnapshot).
 */
export interface SteamStateSnapshot extends PartnerStateSnapshot {
  inventories: Record<string, InventoryEntry>;
  tradeHolds: Record<string, TradeHoldState>;
  limitedAccounts: Record<string, LimitedAccountState>;
}

export function exportSteamState(): SteamStateSnapshot {
  const out: SteamStateSnapshot = {
    inventories: {},
    tradeHolds: {},
    limitedAccounts: {},
    ...exportPartnerState(),
  };
  for (const [id, entry] of inventories) out.inventories[id] = copyEntry(entry);
  for (const [id, hold] of tradeHolds) out.tradeHolds[id] = { ...hold };
  for (const [id, limited] of limitedAccounts) out.limitedAccounts[id] = { ...limited };
  return out;
}

/**
 * T172d — replace the whole state with a snapshot. Every entry goes through the
 * same validation as the control surface (resolveItem, parseVisibility, the
 * trade-hold / limited setters), so a hand-edited or damaged state file is
 * refused instead of loaded half-way. On a failure nothing is replaced.
 */
export function importSteamState(snapshot: unknown): void {
  if (snapshot === null || typeof snapshot !== 'object') {
    throw new InventoryControlError('state snapshot must be an object');
  }
  const s = snapshot as Partial<Record<keyof SteamStateSnapshot, unknown>>;
  const nextInventories = new Map<string, InventoryEntry>();
  const nextHolds = new Map<string, TradeHoldState>();
  const nextLimited = new Map<string, LimitedAccountState>();
  const asRecord = (value: unknown, name: string): Record<string, unknown> => {
    if (value === undefined) return {};
    if (value === null || typeof value !== 'object' || Array.isArray(value)) {
      throw new InventoryControlError(`state.${name} must be an object`);
    }
    return value as Record<string, unknown>;
  };
  for (const [id, raw] of Object.entries(asRecord(s.inventories, 'inventories'))) {
    const entry = raw as { visibility?: unknown; items?: unknown };
    if (!Array.isArray(entry?.items)) {
      throw new InventoryControlError(`state.inventories.${id}.items must be an array`);
    }
    // A twin's source must be in the snapshot itself, not in the state being replaced.
    const items = (entry.items as InventoryItemSpec[]).map((spec) =>
      resolveItem(spec, () => undefined),
    );
    nextInventories.set(id, { visibility: parseVisibility(entry.visibility), items });
  }
  for (const [id, raw] of Object.entries(asRecord(s.tradeHolds, 'tradeHolds'))) {
    const hold = raw as Partial<TradeHoldState>;
    if (typeof hold?.active !== 'boolean') {
      throw new InventoryControlError(`state.tradeHolds.${id}.active must be a boolean`);
    }
    const seconds = hold.escrowEndDurationSeconds;
    if (typeof seconds !== 'number' || !Number.isFinite(seconds) || seconds < 0) {
      throw new InventoryControlError(`state.tradeHolds.${id} has a bad duration`);
    }
    nextHolds.set(id, { active: hold.active, escrowEndDurationSeconds: seconds });
  }
  for (const [id, raw] of Object.entries(asRecord(s.limitedAccounts, 'limitedAccounts'))) {
    const limited = (raw as Partial<LimitedAccountState>)?.limited;
    if (typeof limited !== 'boolean') {
      throw new InventoryControlError(`state.limitedAccounts.${id}.limited must be a boolean`);
    }
    nextLimited.set(id, { limited });
  }
  let applyPartner: () => void;
  try {
    applyPartner = prepareImportPartnerState(s as Partial<Record<string, unknown>>);
  } catch (err) {
    if (err instanceof PartnerStateError) throw new InventoryControlError(err.message);
    throw err;
  }
  resetSteamState();
  for (const [id, entry] of nextInventories) inventories.set(id, entry);
  for (const [id, hold] of nextHolds) tradeHolds.set(id, hold);
  for (const [id, limited] of nextLimited) limitedAccounts.set(id, limited);
  applyPartner();
}

export interface InventoryHttpResponse {
  status: number;
  body: Record<string, unknown>;
}

/**
 * The `GET /api/inventory/:steamId` answer, status code included.
 *
 * Status codes mirror the real sidecar byte for byte (08 §2.3 → 200 / 422
 * INVENTORY_PRIVATE / 503 STEAM_UNAVAILABLE, `sidecar-steam/src/api/routes.ts`)
 * and carry `visibility` in the body ALONGSIDE them. Collapsing every outcome
 * onto 200 would leave the backend's status-code branch — the one an older
 * consumer relies on — unexercised by every e2e run.
 *
 * @param market the read was made with a reservation (08 §11.2): a list says
 * whether it is `complete`.
 */
export function inventoryResponse(
  steamId: string,
  now: Date = new Date(),
  market = false,
): InventoryHttpResponse {
  const entry = getInventory(steamId);
  // T172g — a trade-protected item is neither listed nor counted: the
  // public inventory does not show it for its 7 days (G1, S18).
  const visible = entry.items.filter((it) => !isProtected(it, now)).map(toWireItem);
  const complete = entry.visibility !== 'NOT_COMPLETE';
  const readable = complete || (market && visible.length > 0);
  switch (readable ? entry.visibility : 'UNAVAILABLE') {
    case 'PRIVATE':
      return {
        status: 422,
        body: {
          visibility: entry.visibility,
          code: 'INVENTORY_PRIVATE',
          error: `Steam inventory for ${steamId} is private`,
        },
      };
    case 'UNAVAILABLE':
      return {
        status: 503,
        body: {
          visibility: 'UNAVAILABLE',
          code: 'STEAM_UNAVAILABLE',
          error: `Steam inventory for ${steamId} is temporarily unavailable`,
        },
      };
    case 'NO_INVENTORY':
      // T172d — byte for byte the real service's 404 branch
      // (sidecar-steam/contracts/inventory/no-inventory.response.json).
      return {
        status: 404,
        body: {
          visibility: entry.visibility,
          code: 'INVENTORY_NOT_FOUND',
          error: `Steam account ${steamId} has no CS2 inventory`,
        },
      };
    default:
      return {
        status: 200,
        body: {
          visibility: 'PUBLIC',
          items: visible,
          totalCount: visible.length + (complete ? 0 : 1),
          tradeableCount: visible.filter((it) => it.tradable).length,
          ...(market ? { complete } : {}),
        },
      };
  }
}

// ---------------------------------------------------------------------------
// T172g — the platform account's partner-inventory read (contract §1/§2).
// ---------------------------------------------------------------------------

const STEAM_ID64_REGEX = /^7656119[0-9]{10}$/;

/** Contract §2 asset property: all five fields, absent ones as null. */
export interface PartnerAssetProperty {
  propertyId: number;
  name: string;
  intValue: string | null;
  floatValue: string | null;
  stringValue: string | null;
}

function partnerAsset(item: FakeInventoryItem): {
  assetId: string;
  assetProperties: PartnerAssetProperty[];
} {
  return {
    assetId: item.assetId,
    assetProperties: (item.assetProperties ?? []).map((p) => ({
      propertyId: p.propertyId,
      name: p.name,
      intValue: p.intValue ?? null,
      floatValue: p.floatValue ?? null,
      stringValue: p.stringValue ?? null,
    })),
  };
}

function unreadable(code: string, error: string): InventoryHttpResponse {
  return { status: 503, body: { result: 'UNREADABLE', code, error } };
}

/**
 * `GET /api/partner-inventory/:steamId?token=` as the real sidecar answers it.
 * Context 16 holds the protected items, context 2 the rest — always both, in
 * this order. As measured (2026-12-08), context 16 arrives with an empty
 * `rgInventory` and only `rgAssetProperties`, so a protected item WITHOUT
 * properties is not listed there at all. The token never appears in a body.
 */
export function partnerInventoryResponse(
  steamId: string,
  token: unknown,
  now: Date = new Date(),
): InventoryHttpResponse {
  if (!STEAM_ID64_REGEX.test(steamId)) {
    return { status: 400, body: { error: 'steamId must be a valid SteamID64' } };
  }
  if (typeof token !== 'string' || !TRADE_TOKEN_REGEX.test(token)) {
    return {
      status: 400,
      body: { error: 'token is required and must match ^[A-Za-z0-9_-]{1,20}$' },
    };
  }
  if (isPlatformSessionDown()) {
    return unreadable('PLATFORM_SESSION_DOWN', 'platform account session is down (simulated)');
  }
  if (isRateLimited(now)) {
    return unreadable('RATE_LIMITED', 'platform account is cooling down after 429 (simulated)');
  }
  if (isPartnerUnavailable(steamId)) {
    return unreadable('STEAM_UNAVAILABLE', `partner inventory of ${steamId} could not be read`);
  }
  if (isLinkInvalid(steamId, token)) {
    return {
      status: 422,
      body: {
        result: 'INVALID_LINK',
        code: 'TRADE_LINK_INVALID',
        error: `the trade link of ${steamId} is no longer valid (simulated)`,
      },
    };
  }
  const entry = getInventory(steamId);
  if (entry.visibility !== 'PUBLIC') {
    // Private / unavailable / no-inventory: not measured on the partner read →
    // unreadable, never a guessed READ (contract §2).
    return unreadable('STEAM_UNAVAILABLE', `partner inventory of ${steamId} could not be read`);
  }
  const protectedItems = entry.items.filter(
    (it) => isProtected(it, now) && (it.assetProperties?.length ?? 0) > 0,
  );
  const openItems = entry.items.filter((it) => !isProtected(it, now));
  return {
    status: 200,
    body: {
      result: 'READ',
      contexts: [
        { contextId: 16, assets: protectedItems.map(partnerAsset) },
        { contextId: 2, assets: openItems.map(partnerAsset) },
      ],
    },
  };
}
