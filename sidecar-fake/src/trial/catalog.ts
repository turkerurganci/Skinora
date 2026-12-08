import type { FakeInventoryItem } from '../inventoryStore.js';
import { deriveTrace, traceProperties, type ItemTrace } from '../itemTrace.js';

/**
 * T172d — the trial catalog. Unlike the e2e catalog these are real CS2 items:
 * `marketHashName` is the real market name, so the price-deviation rule reads a
 * real price. `name` — the field the backend copies into `Transactions.ItemName`
 * (TransactionCreationService) — starts with `[TAKLİT] ` (owner decision S7,
 * 2026-12-01): every transaction opened on a simulated item stays recognizable
 * in the database, on every screen, in every notification and report.
 *
 * `iconUrl` is empty: the plan asked for measured Steam CDN icon paths, but the
 * Steam market endpoint answered 404 from the trial PC on 2026-12-01, so no
 * path could be measured; the UI already renders an item without an image (the
 * e2e catalog has none either). The class ids are this catalog's own — the
 * backend only compares them with each other.
 */
export const SIMULATED_NAME_PREFIX = '[TAKLİT] ';

interface CatalogTemplate {
  classId: string;
  instanceId: string;
  marketHashName: string;
  type: string;
  exterior: string;
  /** Float range of the exterior — the generated wear value stays inside it. */
  wear: [number, number];
  /**
   * T172g — the skin's item definition and paint kit (certificate fields 3 / 4).
   * Public CS2 values as known, not measured here; the backend only compares
   * traces with each other, so a wrong value cannot change a decision.
   */
  defindex: number;
  paintindex: number;
}

const FIELD_TESTED: [number, number] = [0.15, 0.38];
const MINIMAL_WEAR: [number, number] = [0.07, 0.15];
const FACTORY_NEW: [number, number] = [0.0, 0.07];

const TEMPLATES: Readonly<Record<string, CatalogTemplate>> = {
  AK47_REDLINE_FT: {
    classId: '7210001001',
    instanceId: '0',
    marketHashName: 'AK-47 | Redline (Field-Tested)',
    type: 'Classified Rifle',
    exterior: 'Field-Tested',
    wear: FIELD_TESTED,
    defindex: 7,
    paintindex: 282,
  },
  AWP_ASIIMOV_FT: {
    classId: '7210001002',
    instanceId: '0',
    marketHashName: 'AWP | Asiimov (Field-Tested)',
    type: 'Covert Sniper Rifle',
    exterior: 'Field-Tested',
    wear: FIELD_TESTED,
    defindex: 9,
    paintindex: 279,
  },
  M4A1S_HYPER_BEAST_FT: {
    classId: '7210001003',
    instanceId: '0',
    marketHashName: 'M4A1-S | Hyper Beast (Field-Tested)',
    type: 'Covert Rifle',
    exterior: 'Field-Tested',
    wear: FIELD_TESTED,
    defindex: 60,
    paintindex: 430,
  },
  GLOCK_WATER_ELEMENTAL_MW: {
    classId: '7210001004',
    instanceId: '0',
    marketHashName: 'Glock-18 | Water Elemental (Minimal Wear)',
    type: 'Classified Pistol',
    exterior: 'Minimal Wear',
    wear: MINIMAL_WEAR,
    defindex: 4,
    paintindex: 353,
  },
  USP_CORTEX_FT: {
    classId: '7210001005',
    instanceId: '0',
    marketHashName: 'USP-S | Cortex (Field-Tested)',
    type: 'Classified Pistol',
    exterior: 'Field-Tested',
    wear: FIELD_TESTED,
    defindex: 61,
    paintindex: 705,
  },
  DEAGLE_BLAZE_FN: {
    classId: '7210001006',
    instanceId: '0',
    marketHashName: 'Desert Eagle | Blaze (Factory New)',
    type: 'Restricted Pistol',
    exterior: 'Factory New',
    wear: FACTORY_NEW,
    defindex: 1,
    paintindex: 37,
  },
};

export const TRIAL_CATALOG_KEYS: readonly string[] = Object.keys(TEMPLATES);

/** Thrown for an unknown catalog key (the control surface maps it to 400). */
export class UnknownCatalogItemError extends Error {}

/**
 * A full item for `assetId` from a catalog key.
 *
 * T172g — by default the item carries a trace (defindex / paintindex of the
 * real skin, wear inside the exterior's range, pattern — both derived from this
 * first asset id, so items differ from each other) and properties 1 / 2 / 6,
 * the certificate encoded with `assetId`. `traceable: false` gives an item with
 * no asset properties at all (no certificate — the "izsiz eşya" scenario);
 * `trace` gives an explicit one (a twin).
 */
export function trialItem(
  key: string,
  assetId: string,
  opts: { traceable?: boolean; trace?: ItemTrace } = {},
): FakeInventoryItem {
  const t = TEMPLATES[key];
  if (!t) {
    throw new UnknownCatalogItemError(
      `unknown catalog item '${key}' (known: ${TRIAL_CATALOG_KEYS.join(', ')})`,
    );
  }
  const item: FakeInventoryItem = {
    assetId,
    classId: t.classId,
    instanceId: t.instanceId,
    name: SIMULATED_NAME_PREFIX + t.marketHashName,
    marketHashName: t.marketHashName,
    type: t.type,
    exterior: t.exterior,
    iconUrl: '',
    tradable: true,
    marketable: true,
  };
  if (opts.traceable === false) {
    item.traceable = false;
    return item;
  }
  const trace =
    opts.trace ??
    deriveTrace(assetId, { defindex: t.defindex, paintindex: t.paintindex, wearRange: t.wear });
  item.trace = trace;
  item.assetProperties = traceProperties(trace, assetId);
  return item;
}

/** The catalog as a list (the CLI's `catalog` command). */
export function describeCatalog(): { key: string; name: string; classId: string }[] {
  return TRIAL_CATALOG_KEYS.map((key) => ({
    key,
    name: SIMULATED_NAME_PREFIX + TEMPLATES[key].marketHashName,
    classId: TEMPLATES[key].classId,
  }));
}
