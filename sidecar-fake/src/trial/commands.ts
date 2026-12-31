import { fakeAssetId } from '../ids.js';
import {
  DEFAULT_PROTECTION_DAYS,
  InventoryControlError,
  expireProtection,
  getInventory,
  getLimitedAccount,
  getTradeHold,
  isProtected,
  reverseTrade,
  setInventory,
  setLimitedAccount,
  setTradeHold,
  simulateTrade,
  type FakeInventoryItem,
} from '../inventoryStore.js';
import {
  PartnerStateError,
  exportPartnerState,
  invalidLinkCount,
  isPartnerUnavailable,
  isPlatformSessionDown,
  markLinkInvalid,
  markLinkValid,
  setPartnerUnavailable,
  setPlatformSessionDown,
  setRateLimit,
} from '../partnerState.js';
import { describeCatalog, trialItem, UnknownCatalogItemError } from './catalog.js';
import {
  exportTrialState,
  isLimitedUnavailable,
  isTradeHoldUnavailable,
  resetTrialState,
  setLimitedUnavailable,
  setTradeHoldUnavailable,
} from './trialState.js';

/**
 * T172d — the trial control commands (DEPLOY_RUNBOOK §K.9). Pure state
 * transitions over `inventoryStore` + `trialState`; the control server
 * (controlServer.ts) adds the note rule, persistence, journal, metrics and log.
 *
 * Every command that changes state is a WRITE and needs an operator note (the
 * scenario id, e.g. `S5.5`). The ids a command needs from a transaction
 * (seller / buyer steamId, ItemAssetId, ItemClassId, DeliveredBuyerAssetId) are
 * passed explicitly — the host wrapper `scripts/trial/steam-fake.sh --tx <id>`
 * reads them with a read-only SELECT; the simulation itself never touches the
 * database.
 */

export class ControlCommandError extends Error {}

export interface ControlRequest {
  command?: unknown;
  args?: unknown;
  note?: unknown;
}

export interface CommandOutcome {
  write: boolean;
  result: unknown;
  /** Short before/after view of the steamIds the command touched (journal). */
  before?: Record<string, unknown>;
  after?: Record<string, unknown>;
}

const STEAM_ID64 = /^7656119[0-9]{10}$/;

/** Commands that change state — the note rule and the journal apply to them. */
export const WRITE_COMMANDS: ReadonlySet<string> = new Set([
  'seed',
  'add',
  'remove',
  'visibility',
  'hold',
  'limited',
  'deliver',
  'send-elsewhere',
  'reverse',
  'sell-on',
  'wrong-item',
  'reset',
  // T172g — trade protection and the platform account's partner reads.
  'twin',
  'expire-protection',
  'link-invalid',
  'link-valid',
  'partner-unavailable',
  'rate-limit',
  'session-down',
]);

export const READ_COMMANDS: ReadonlySet<string> = new Set(['state', 'catalog']);

type Args = Record<string, unknown>;

function str(args: Args, name: string, required = true): string {
  const value = args[name];
  if (value === undefined || value === null || value === '') {
    if (required) throw new ControlCommandError(`--${name} is required`);
    return '';
  }
  if (typeof value !== 'string') throw new ControlCommandError(`--${name} must be a string`);
  return value.trim();
}

function steamId(args: Args, name: string): string {
  const value = str(args, name);
  if (!STEAM_ID64.test(value)) {
    throw new ControlCommandError(`--${name} '${value}' is not a SteamID64`);
  }
  return value;
}

function assetId(args: Args, name: string, required = true): string {
  const value = str(args, name, required);
  if (value !== '' && !/^[0-9]{1,20}$/.test(value)) {
    throw new ControlCommandError(`--${name} '${value}' is not a Steam asset id`);
  }
  return value;
}

function list(args: Args, name: string): string[] {
  const value = args[name];
  const items = Array.isArray(value) ? value : typeof value === 'string' ? [value] : [];
  if (items.length === 0 || items.some((v) => typeof v !== 'string' || v.trim() === '')) {
    throw new ControlCommandError(`--${name} needs at least one catalog key`);
  }
  return (items as string[]).map((v) => v.trim());
}

function flag(args: Args, name: string): boolean {
  const value = args[name];
  return value === true || value === 'true';
}

function onOff(args: Args, name: string): boolean {
  const value = str(args, name).toLowerCase();
  if (value !== 'on' && value !== 'off') {
    throw new ControlCommandError(`${name} must be on / off, got '${value}'`);
  }
  return value === 'on';
}

/** A non-negative number from a CLI string or a JSON number; undefined when absent. */
function nonNegative(args: Args, name: string): number | undefined {
  const raw = args[name];
  if (raw === undefined || raw === '') return undefined;
  const value = typeof raw === 'number' ? raw : typeof raw === 'string' ? Number(raw) : NaN;
  if (!Number.isFinite(value) || value < 0) {
    throw new ControlCommandError(`--${name} must be a non-negative number`);
  }
  return value;
}

/** T172g — receiver protection for a trade command: `--protection-days N` (default 7, 0 = none). */
function protectionDays(args: Args): number {
  return nonNegative(args, 'protection-days') ?? DEFAULT_PROTECTION_DAYS;
}

let seedCounter = 0;

/** A fresh simulated asset id: seeded with the steamId and the time, never repeating. */
export function newAssetId(steamIdValue: string, now: Date): string {
  seedCounter += 1;
  return fakeAssetId(`trial:${steamIdValue}:${now.toISOString()}:${seedCounter}`);
}

function summary(ids: string[], now: Date = new Date()): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const id of [...new Set(ids)]) {
    const inv = getInventory(id);
    out[id] = {
      visibility: inv.visibility,
      assets: inv.items.map((it) => `${it.assetId}:${it.classId}`),
      // T172g — context 16 (protected) items and items without a certificate.
      protectedAssets: inv.items
        .filter((it) => isProtected(it, now))
        .map((it) => `${it.assetId} until ${it.protectedUntil}`),
      untraceableAssets: inv.items.filter((it) => !it.trace).map((it) => it.assetId),
      tradeHold: isTradeHoldUnavailable(id) ? 'unavailable' : getTradeHold(id),
      limited: isLimitedUnavailable(id) ? 'unavailable' : getLimitedAccount(id).limited,
      partnerUnavailable: isPartnerUnavailable(id),
      invalidLinks: invalidLinkCount(id),
    };
  }
  return out;
}

function catalogItems(
  keys: string[],
  owner: string,
  now: Date,
  opts: { traceable?: boolean } = {},
): FakeInventoryItem[] {
  try {
    return keys.map((key) => trialItem(key, newAssetId(owner, now), opts));
  } catch (err) {
    if (err instanceof UnknownCatalogItemError) throw new ControlCommandError(err.message);
    throw err;
  }
}

/** Where an asset is held now (any inventory), for `twin`. */
function findAsset(asset: string): FakeInventoryItem | undefined {
  const all = exportTrialState().inventories;
  for (const entry of Object.values(all)) {
    const found = entry.items.find((it) => it.assetId === asset);
    if (found) return found;
  }
  return undefined;
}

/**
 * The buyer-side asset of a delivered transaction: `--delivered` when the
 * backend recorded it (DeliveredBuyerAssetId), otherwise the buyer's ONLY item
 * of `--class`. Ambiguity is refused rather than guessed.
 */
function buyerAsset(args: Args, buyer: string): string {
  const delivered = assetId(args, 'delivered', false);
  if (delivered !== '') return delivered;
  const classId = str(args, 'class', false);
  if (classId === '') {
    throw new ControlCommandError('--delivered (DeliveredBuyerAssetId) or --class is required');
  }
  const matches = getInventory(buyer).items.filter((it) => it.classId === classId);
  if (matches.length !== 1) {
    throw new ControlCommandError(
      `${buyer} holds ${matches.length} item(s) of class ${classId} — pass --delivered`,
    );
  }
  return matches[0].assetId;
}

/** A trade into `to`; the receiver's copy is protected for `days` (T172g). */
function trade(from: string, to: string, asset: string, days: number, now: Date) {
  const result = simulateTrade(from, to, asset, { protectionDays: days, now });
  if (!result.ok) throw new ControlCommandError(result.error);
  return result;
}

/** Run one command against the in-memory state. Throws ControlCommandError on bad input. */
export function executeCommand(request: ControlRequest, now: Date = new Date()): CommandOutcome {
  const command = typeof request.command === 'string' ? request.command.trim() : '';
  const args: Args =
    request.args !== null && typeof request.args === 'object' && !Array.isArray(request.args)
      ? (request.args as Args)
      : {};
  try {
    return run(command, args, now);
  } catch (err) {
    if (err instanceof InventoryControlError || err instanceof PartnerStateError) {
      throw new ControlCommandError(err.message);
    }
    throw err;
  }
}

function run(command: string, args: Args, now: Date): CommandOutcome {
  switch (command) {
    case 'state': {
      const id = str(args, 'steamId', false);
      if (id !== '' && !STEAM_ID64.test(id)) {
        throw new ControlCommandError(`--steamId '${id}' is not a SteamID64`);
      }
      if (id !== '') return { write: false, result: summary([id], now) };
      const all = exportTrialState();
      const partner = exportPartnerState();
      return {
        write: false,
        result: {
          ...summary(
            [
              ...Object.keys(all.inventories),
              ...Object.keys(all.tradeHolds),
              ...Object.keys(all.limitedAccounts),
              ...all.tradeHoldUnavailable,
              ...all.limitedUnavailable,
              ...partner.partnerUnavailable,
              ...Object.keys(partner.invalidTradeTokens),
            ],
            now,
          ),
          // T172g — the platform account (not a steamId).
          platform: {
            sessionDown: partner.platformSessionDown,
            rateLimitedUntil: partner.rateLimitedUntil,
          },
        },
      };
    }
    case 'catalog':
      return { write: false, result: describeCatalog() };

    case 'seed':
    case 'add': {
      const id = steamId(args, 'steamId');
      const before = summary([id], now);
      // T172g — `--untraceable`: items without a certificate ("izsiz eşya").
      const traceable = !flag(args, 'untraceable');
      const fresh = catalogItems(list(args, 'catalog'), id, now, { traceable });
      const items = command === 'seed' ? fresh : [...getInventory(id).items, ...fresh];
      setInventory(id, { items });
      return {
        write: true,
        result: {
          steamId: id,
          added: fresh.map((it) => ({ assetId: it.assetId, name: it.name, traceable })),
        },
        before,
        after: summary([id], now),
      };
    }
    // T172g — a second item with the SAME trace as an existing one (ikiz iz):
    // same fields, a new asset id (certificate re-encoded), unprotected.
    case 'twin': {
      const id = steamId(args, 'steamId');
      const source = assetId(args, 'asset');
      const original = findAsset(source);
      if (!original) throw new ControlCommandError(`no inventory holds asset ${source}`);
      if (!original.trace) {
        throw new ControlCommandError(`asset ${source} has no certificate — nothing to twin`);
      }
      const before = summary([id], now);
      const twin: FakeInventoryItem = { ...original, assetId: newAssetId(id, now) };
      delete twin.protectedUntil;
      setInventory(id, { items: [...getInventory(id).items, twin] });
      return {
        write: true,
        result: { steamId: id, twinOf: source, assetId: twin.assetId },
        before,
        after: summary([id], now),
      };
    }
    // T172g — protection ends now: context 16 → 2, public inventory shows it.
    case 'expire-protection': {
      const id = steamId(args, 'steamId');
      const asset = assetId(args, 'asset');
      const before = summary([id], now);
      expireProtection(id, asset, now);
      return {
        write: true,
        result: { steamId: id, assetId: asset, protected: false },
        before,
        after: summary([id], now),
      };
    }
    // T172g — the buyer replaced their trade link: reads with THIS token → 422.
    case 'link-invalid':
    case 'link-valid': {
      const id = steamId(args, 'steamId');
      const token = str(args, 'token', command === 'link-invalid');
      const before = summary([id], now);
      if (command === 'link-invalid') markLinkInvalid(id, token);
      else markLinkValid(id, token === '' ? undefined : token);
      // The token itself is never echoed (contract §1); the control server
      // also redacts it from the journal and the log.
      return {
        write: true,
        result: { steamId: id, invalidLinks: invalidLinkCount(id) },
        before,
        after: summary([id], now),
      };
    }
    case 'partner-unavailable': {
      const id = steamId(args, 'steamId');
      const on = onOff(args, 'value');
      const before = summary([id], now);
      setPartnerUnavailable(id, on);
      return {
        write: true,
        result: { steamId: id, partnerUnavailable: on },
        before,
        after: summary([id], now),
      };
    }
    case 'rate-limit': {
      const seconds = nonNegative(args, 'seconds');
      if (seconds === undefined) throw new ControlCommandError('--seconds is required (0 clears)');
      const until = setRateLimit(seconds, now);
      return { write: true, result: { rateLimitedUntil: until } };
    }
    case 'session-down': {
      const before = isPlatformSessionDown();
      setPlatformSessionDown(onOff(args, 'value'));
      return {
        write: true,
        result: { platformSessionDown: isPlatformSessionDown() },
        before: { platformSessionDown: before },
        after: { platformSessionDown: isPlatformSessionDown() },
      };
    }
    case 'remove': {
      const id = steamId(args, 'steamId');
      const asset = assetId(args, 'asset');
      const before = summary([id], now);
      const items = getInventory(id).items;
      if (!items.some((it) => it.assetId === asset)) {
        throw new ControlCommandError(`${id} does not hold asset ${asset}`);
      }
      setInventory(id, { items: items.filter((it) => it.assetId !== asset) });
      return {
        write: true,
        result: { steamId: id, removed: asset },
        before,
        after: summary([id], now),
      };
    }
    case 'visibility': {
      const id = steamId(args, 'steamId');
      const value = str(args, 'value').toLowerCase();
      const map: Record<string, string> = {
        public: 'PUBLIC',
        private: 'PRIVATE',
        unavailable: 'UNAVAILABLE',
        'no-inventory': 'NO_INVENTORY',
        'not-complete': 'NOT_COMPLETE',
      };
      if (!map[value]) {
        throw new ControlCommandError(
          `visibility must be one of ${Object.keys(map).join(' / ')}, got '${value}'`,
        );
      }
      const before = summary([id]);
      setInventory(id, { visibility: map[value] });
      return {
        write: true,
        result: { steamId: id, visibility: map[value] },
        before,
        after: summary([id]),
      };
    }
    case 'hold': {
      const id = steamId(args, 'steamId');
      const ma = str(args, 'ma').toLowerCase();
      const before = summary([id]);
      if (ma === 'unavailable') {
        setTradeHoldUnavailable(id, true);
      } else if (ma === 'on' || ma === 'off') {
        const rawSeconds = args.seconds;
        const seconds =
          rawSeconds === undefined || rawSeconds === '' ? undefined : Number(rawSeconds);
        if (seconds !== undefined && (!Number.isInteger(seconds) || seconds < 0)) {
          throw new ControlCommandError('--seconds must be a non-negative integer');
        }
        setTradeHold(id, { active: ma === 'on', escrowEndDurationSeconds: seconds });
        setTradeHoldUnavailable(id, false);
      } else {
        throw new ControlCommandError(`--ma must be on / off / unavailable, got '${ma}'`);
      }
      return { write: true, result: { steamId: id, ma }, before, after: summary([id]) };
    }
    case 'limited': {
      const id = steamId(args, 'steamId');
      const value = str(args, 'value').toLowerCase();
      const before = summary([id]);
      if (value === 'unavailable') {
        setLimitedUnavailable(id, true);
      } else if (value === 'on' || value === 'off') {
        setLimitedAccount(id, { limited: value === 'on' });
        setLimitedUnavailable(id, false);
      } else {
        throw new ControlCommandError(`limited must be on / off / unavailable, got '${value}'`);
      }
      return { write: true, result: { steamId: id, limited: value }, before, after: summary([id]) };
    }

    // "teslim edildi" — the seller's asset moves to the buyer under a new id.
    // T172g — the buyer's copy is trade protected for --protection-days (default
    // 7, 0 = none): missing from the public inventory, context 16 of the
    // partner read, context 2 once the time passes (or `expire-protection`).
    case 'deliver': {
      const seller = steamId(args, 'seller');
      const buyer = steamId(args, 'buyer');
      const asset = assetId(args, 'asset');
      const days = protectionDays(args);
      const before = summary([seller, buyer], now);
      const moved = trade(seller, buyer, asset, days, now);
      return {
        write: true,
        result: {
          from: seller,
          to: buyer,
          assetId: asset,
          buyerAssetId: moved.newAssetId,
          protectedUntil: moved.item.protectedUntil ?? null,
        },
        before,
        after: summary([seller, buyer], now),
      };
    }
    // The seller gives the item to a third account (ambiguous departure).
    case 'send-elsewhere': {
      const seller = steamId(args, 'seller');
      const to = steamId(args, 'to');
      const asset = assetId(args, 'asset');
      const days = protectionDays(args);
      const before = summary([seller, to], now);
      const moved = trade(seller, to, asset, days, now);
      return {
        write: true,
        result: { from: seller, to, assetId: asset, newAssetId: moved.newAssetId },
        before,
        after: summary([seller, to], now),
      };
    }
    // "geri alındı" — the delivered item returns to the seller. Default: under
    // the ORIGINAL ItemAssetId (the settlement check's reversal signature);
    // --rotate: under a new id (ambiguous departure). T172g: only a PROTECTED
    // item can be reversed (Steam FAQ); --seller-context 2|16 says where it
    // lands on the seller's side (default 2; real behaviour not measured); the
    // certificate is re-encoded with the returned id.
    case 'reverse': {
      const seller = steamId(args, 'seller');
      const buyer = steamId(args, 'buyer');
      const original = assetId(args, 'asset');
      const fromBuyer = buyerAsset(args, buyer);
      const rotate = flag(args, 'rotate');
      const contextRaw = str(args, 'seller-context', false);
      const sellerContext = contextRaw === '' ? 2 : Number(contextRaw);
      if (sellerContext !== 2 && sellerContext !== 16) {
        throw new ControlCommandError(`--seller-context must be 2 or 16, got '${contextRaw}'`);
      }
      const before = summary([seller, buyer], now);
      const moved = reverseTrade(buyer, seller, fromBuyer, {
        newAssetId: rotate ? undefined : original,
        sellerContext,
        now,
      });
      if (!moved.ok) throw new ControlCommandError(moved.error);
      return {
        write: true,
        result: {
          from: buyer,
          to: seller,
          buyerAssetId: fromBuyer,
          sellerAssetId: moved.newAssetId,
          originalIdKept: !rotate,
          sellerContext,
        },
        before,
        after: summary([seller, buyer], now),
      };
    }
    // The buyer passes the delivered item on (ambiguous departure → admin).
    // T172g: refused while the buyer's copy is protected (Steam: protected
    // items cannot be transferred) — `expire-protection` first.
    case 'sell-on': {
      const buyer = steamId(args, 'buyer');
      const to = steamId(args, 'to');
      const fromBuyer = buyerAsset(args, buyer);
      const days = protectionDays(args);
      const before = summary([buyer, to], now);
      const moved = trade(buyer, to, fromBuyer, days, now);
      return {
        write: true,
        result: { from: buyer, to, assetId: fromBuyer, newAssetId: moved.newAssetId },
        before,
        after: summary([buyer, to], now),
      };
    }
    // The seller's asset leaves, but an item of ANOTHER class reaches the buyer
    // (T172g: protected like any traded item, --protection-days).
    case 'wrong-item': {
      const seller = steamId(args, 'seller');
      const buyer = steamId(args, 'buyer');
      const asset = assetId(args, 'asset');
      const [key] = list(args, 'catalog');
      const days = protectionDays(args);
      const before = summary([seller, buyer], now);
      const sellerItems = getInventory(seller).items;
      const original = sellerItems.find((it) => it.assetId === asset);
      if (!original) throw new ControlCommandError(`${seller} does not hold asset ${asset}`);
      if (isProtected(original, now)) {
        throw new ControlCommandError(
          `asset ${asset} is trade protected and cannot be transferred`,
        );
      }
      const [other] = catalogItems([key], buyer, now);
      if (other.classId === original.classId) {
        throw new ControlCommandError(`--catalog ${key} is the same class as the listed item`);
      }
      if (days > 0) {
        other.protectedUntil = new Date(now.getTime() + days * 86_400_000).toISOString();
      }
      setInventory(seller, { items: sellerItems.filter((it) => it.assetId !== asset) });
      setInventory(buyer, { items: [...getInventory(buyer).items, other] });
      return {
        write: true,
        result: {
          removedFromSeller: asset,
          buyerReceived: {
            assetId: other.assetId,
            classId: other.classId,
            protectedUntil: other.protectedUntil ?? null,
          },
        },
        before,
        after: summary([seller, buyer], now),
      };
    }
    case 'reset': {
      if (!flag(args, 'confirm')) {
        throw new ControlCommandError('reset needs --confirm (the journal is kept)');
      }
      resetTrialState();
      return { write: true, result: { reset: true } };
    }
    default:
      throw new ControlCommandError(
        `unknown command '${command}' (write: ${[...WRITE_COMMANDS].join(', ')}; ` +
          `read: ${[...READ_COMMANDS].join(', ')}, journal)`,
      );
  }
}
