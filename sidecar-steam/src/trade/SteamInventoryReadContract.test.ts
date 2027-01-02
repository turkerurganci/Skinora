import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, it, expect, vi } from 'vitest';

vi.mock('../logger.js', () => ({
  logger: {
    info: vi.fn(),
    warn: vi.fn(),
    error: vi.fn(),
    debug: vi.fn(),
    child: vi.fn().mockReturnThis(),
  },
}));

import { HttpInventoryFetcher } from './HttpInventoryFetcher.js';
import { buildInventoryResponse, InventoryService } from './InventoryService.js';
import { InMemoryInventoryCache } from '../cache/InventoryCache.js';

/**
 * T125 — contract tests over the LIVE inventory pagination consumer
 * ({@link HttpInventoryFetcher}).
 *
 * The `InventoryService` tests inject an `InventoryFetcher` double, which
 * means the actual reader of Steam's `more_items` / `last_assetid` protocol is
 * not exercised there. These tests stub only `fetch`, so the assertions land on
 * the real termination rule.
 *
 * T224: until then these ran over the `steamcommunity` package, which
 * production had stopped using (F2). The package is gone; every earlier
 * expectation is unchanged.
 *
 * Why it matters (T122 §4.2, finding B9): Steam omits `more_items` entirely on
 * the last page rather than sending `more_items: 0`. The reader terminates on
 * a truthiness test, which handles absence correctly. A consumer that required
 * the key, or compared it to `0`, would either reject the final page or loop
 * forever. These tests fail loudly if a change breaks that rule.
 */

const STEAM_ID = '76561198000000001';
const CS2_APP_ID = 730;

/** One page of Steam's `/inventory/{id}/730/2` response. */
interface InventoryPage {
  success: number;
  assets: Array<Record<string, unknown>>;
  descriptions: Array<Record<string, unknown>>;
  total_inventory_count: number;
  more_items?: number;
  last_assetid?: string;
  asset_properties?: Array<Record<string, unknown>>;
}

interface CapturedRequest {
  uri: string;
  startAssetId: string | undefined;
}

/**
 * Build a `fetch` that serves `pages` in order, recording what each request
 * asked for. `fetchImpl` is the single seam every page read funnels through.
 */
function steamServing(pages: InventoryPage[]): {
  fetchImpl: typeof fetch;
  requests: CapturedRequest[];
} {
  const requests: CapturedRequest[] = [];
  const fetchImpl = async (input: unknown): Promise<Response> => {
    const index = requests.length;
    const url = new URL(String(input));
    requests.push({
      uri: url.origin + url.pathname,
      startAssetId: url.searchParams.get('start_assetid') ?? undefined,
    });
    const page = pages[index];
    if (!page) {
      throw new Error(`unexpected request #${index + 1} — only ${pages.length} page(s) staged`);
    }
    return new Response(JSON.stringify(page), { status: 200 });
  };
  return { fetchImpl: fetchImpl as typeof fetch, requests };
}

function asset(assetid: string, classid = '310776959', instanceid = '188530139') {
  return { appid: CS2_APP_ID, contextid: '2', assetid, classid, instanceid, amount: '1' };
}

function description(classid = '310776959', instanceid = '188530139', overrides = {}) {
  return {
    appid: CS2_APP_ID,
    classid,
    instanceid,
    name: 'AK-47 | Redline',
    market_hash_name: 'AK-47 | Redline (Field-Tested)',
    type: 'Classified Rifle',
    tradable: 1,
    marketable: 1,
    icon_url: 'abc123',
    tags: [{ category: 'Exterior', localized_tag_name: 'Field-Tested' }],
    ...overrides,
  };
}

describe('inventory pagination consumer (T125 — T122 §4.2 / B9)', () => {
  it('terminates when the last page OMITS more_items entirely', async () => {
    const { fetchImpl, requests } = steamServing([
      {
        success: 1,
        assets: [asset('1'), asset('2')],
        descriptions: [description()],
        more_items: 1,
        last_assetid: '2',
        total_inventory_count: 3,
      },
      {
        // T122-B measured exactly this: the final page carries neither
        // `more_items` nor `last_assetid`. "No continuation" is the ABSENCE of
        // the key, not `more_items: 0`.
        success: 1,
        assets: [asset('3')],
        descriptions: [description()],
        total_inventory_count: 3,
      },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');

    expect(requests).toHaveLength(2);
    expect(result.items.map((i) => String(i.assetid))).toEqual(['1', '2', '3']);
    expect(result.totalInventoryCount).toBe(3);
  });

  it('terminates when more_items is absent even if the page carries last_assetid', async () => {
    // Without this page a reader that compared `more_items` to `0` would stay
    // green: on the pages above the missing `last_assetid` stops it as well.
    const { fetchImpl, requests } = steamServing([
      {
        success: 1,
        assets: [asset('1')],
        descriptions: [description()],
        last_assetid: '1',
        total_inventory_count: 1,
      },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');

    expect(requests).toHaveLength(1);
    expect(result.items).toHaveLength(1);
  });

  it('follows last_assetid as the next page cursor', async () => {
    const { fetchImpl, requests } = steamServing([
      {
        success: 1,
        assets: [asset('1')],
        descriptions: [description()],
        more_items: 1,
        last_assetid: '1',
        total_inventory_count: 2,
      },
      { success: 1, assets: [asset('2')], descriptions: [description()], total_inventory_count: 2 },
    ]);

    await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');

    expect(requests[0].startAssetId).toBeUndefined();
    expect(requests[1].startAssetId).toBe('1');
  });

  it('terminates on a single page that omits more_items (one-page inventory)', async () => {
    // The shape of the committed T122-B owner capture: total_inventory_count 1,
    // no more_items, no last_assetid. Exactly one request must be issued.
    const { fetchImpl, requests } = steamServing([
      { success: 1, assets: [asset('1')], descriptions: [description()], total_inventory_count: 1 },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');

    expect(requests).toHaveLength(1);
    expect(result.items).toHaveLength(1);
    expect(result.totalInventoryCount).toBe(1);
  });

  it('reports total_inventory_count from the LAST page, covering every page', async () => {
    const { fetchImpl } = steamServing([
      {
        success: 1,
        assets: [asset('1')],
        descriptions: [description()],
        more_items: 1,
        last_assetid: '1',
        // Differs from the last page on purpose: equal totals would not show
        // which page the number came from.
        total_inventory_count: 3,
      },
      { success: 1, assets: [asset('2')], descriptions: [description()], total_inventory_count: 2 },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');

    // The short-read guard compares merged length against this number, so it
    // has to describe the whole inventory rather than the final page.
    expect(result.items).toHaveLength(2);
    expect(result.totalInventoryCount).toBe(2);
  });

  it('merges asset_properties onto the assets of each page', async () => {
    const { fetchImpl } = steamServing([
      {
        success: 1,
        assets: [asset('1')],
        descriptions: [description()],
        asset_properties: [
          {
            appid: CS2_APP_ID,
            contextid: '2',
            assetid: '1',
            asset_properties: [
              { propertyid: 2, float_value: '0.138679757714271545', name: 'Wear Rating' },
            ],
          },
        ],
        total_inventory_count: 1,
      },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');
    const mapped = buildInventoryResponse(result.items);

    expect(mapped.items[0].assetProperties).toEqual([
      { propertyId: 2, name: 'Wear Rating', floatValue: '0.138679757714271545' },
    ]);
  });
});

describe('market_tradable_restriction trap (T125 — T122-B8, runbook §6.1)', () => {
  /**
   * The capture the project owner produced from their own Steam session,
   * committed alongside the T122 runbook. Read from the canonical location
   * rather than copied here: the assertion below is about what Steam ACTUALLY
   * returned, and a local copy could drift from the recorded measurement.
   */
  const capture = JSON.parse(
    readFileSync(
      resolve(__dirname, '../../../Docs/INTEGRATION_RUNBOOKS/data/T122_owner_capture.json'),
      'utf8',
    ),
  ) as {
    assets: Array<Record<string, unknown>>;
    descriptions: Array<Record<string, unknown>>;
    asset_properties?: Array<Record<string, unknown>>;
    total_inventory_count: number;
  };

  it('the measured capture pairs tradable:1 with market_tradable_restriction:7', () => {
    const [item] = capture.descriptions;

    // This single row is the whole finding: the item is FREELY TRADABLE right
    // now, and the restriction field still reads 7. The field carries the item
    // CLASS's policy ("restricted for 7 days when acquired via trade/market"),
    // never this asset's current lock state.
    expect(item.tradable).toBe(1);
    expect(item.market_tradable_restriction).toBe(7);
  });

  it('reading the restriction as a lock misclassifies a free item', async () => {
    const { fetchImpl } = steamServing([
      {
        success: 1,
        assets: capture.assets,
        descriptions: capture.descriptions,
        ...(capture.asset_properties ? { asset_properties: capture.asset_properties } : {}),
        total_inventory_count: capture.total_inventory_count,
      },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');
    const raw = result.items[0] as unknown as { market_tradable_restriction: number };

    // What a consumer reading the restriction field WOULD conclude...
    const lockedPerRestrictionField = raw.market_tradable_restriction > 0;
    // ...versus the truth Steam states directly.
    const actuallyTradable = Boolean(result.items[0].tradable);

    expect(lockedPerRestrictionField).toBe(true);
    expect(actuallyTradable).toBe(true);
    // The two disagree. That disagreement is why T125's evidence engine may not
    // read this field — and why it does not read lock state at all: `tradable`
    // itself is class-level and carries no expiry anonymously (runbook §6),
    // so cooldown has no signature the platform can observe.
  });

  it('the mapped wire shape drops the restriction field', async () => {
    const { fetchImpl } = steamServing([
      {
        success: 1,
        assets: capture.assets,
        descriptions: capture.descriptions,
        total_inventory_count: capture.total_inventory_count,
      },
    ]);

    const result = await new HttpInventoryFetcher({ fetchImpl }).fetch(STEAM_ID, 'english');
    const mapped = buildInventoryResponse(result.items);

    expect(mapped.items[0]).not.toHaveProperty('market_tradable_restriction');
    expect(mapped.items[0]).not.toHaveProperty('marketTradableRestriction');
    expect(Object.keys(mapped.items[0])).not.toContain('market_marketable_restriction');
  });
});

/**
 * T228 (⚠ PARA) — what the backend hears when Steam's pages contradict each other.
 * UNAVAILABLE is "not read"; PUBLIC with the item missing or locked is evidence.
 */
describe('a contradictory read is not read, and is not remembered (T228)', () => {
  const first: InventoryPage = {
    success: 1,
    assets: [asset('1')],
    descriptions: [description()],
    more_items: 1,
    last_assetid: '1',
    total_inventory_count: 2,
  };
  const cases: Array<[string, InventoryPage[]]> = [
    [
      'a later page says total 0',
      [first, { success: 1, assets: [], descriptions: [], total_inventory_count: 0 }],
    ],
    [
      'the first page says total 0 and carries an item',
      [
        {
          success: 1,
          assets: [asset('1')],
          descriptions: [description()],
          total_inventory_count: 0,
        },
      ],
    ],
    [
      'an item has no description on any page',
      [
        first,
        { success: 1, assets: [asset('2', '999')], descriptions: [], total_inventory_count: 2 },
      ],
    ],
  ];

  it.each(cases)('%s', async (_name, pages) => {
    const { fetchImpl } = steamServing(pages);
    const cache = new InMemoryInventoryCache();
    const before = { items: [], totalCount: 0, tradeableCount: 0 };
    await cache.set(STEAM_ID, before);

    const result = await new InventoryService(
      new HttpInventoryFetcher({ fetchImpl }),
      cache,
    ).getInventory(STEAM_ID, { refresh: true });

    expect(result.visibility).toBe('UNAVAILABLE');
    expect(await cache.get(STEAM_ID)).toBe(before);
  });

  it('an item described only on an earlier page is read with its name and trade state', async () => {
    const { fetchImpl } = steamServing([
      first,
      { success: 1, assets: [asset('2')], descriptions: [], total_inventory_count: 2 },
    ]);

    const result = await new InventoryService(
      new HttpInventoryFetcher({ fetchImpl }),
      new InMemoryInventoryCache(),
    ).getInventory(STEAM_ID);

    expect(result.visibility).toBe('PUBLIC');
    if (result.visibility !== 'PUBLIC') return;
    expect(result.inventory.tradeableCount).toBe(2);
    expect(result.inventory.items.map((i) => i.marketHashName)).toEqual([
      'AK-47 | Redline (Field-Tested)',
      'AK-47 | Redline (Field-Tested)',
    ]);
  });
});

/**
 * T228 (⚠ PARA) — the four answers that used to look like a complete or an
 * empty inventory although they do not say so. Each must reach the backend as
 * "not read" and leave the cache alone.
 */
describe('an answer that does not prove the whole list is not read (T228)', () => {
  const cases: Array<[string, object[]]> = [
    // The measured answer of ANOTHER context (730/16, runbook §9.2). On 730/2 an
    // empty inventory says total 0; this body says nothing about the items.
    ['success with neither a total nor an item list', [{ success: 1, rwgrsn: -2 }]],
    ['an empty item list without a total', [{ success: 1, assets: [], descriptions: [] }]],
    [
      'items without a total on any page',
      [{ success: 1, assets: [asset('1')], descriptions: [description()] }],
    ],
    [
      'more pages announced without a cursor, total already reached',
      [
        {
          success: 1,
          assets: [asset('1')],
          descriptions: [description()],
          more_items: 1,
          total_inventory_count: 1,
        },
      ],
    ],
    [
      'the same item twice covers a missing one',
      [
        {
          success: 1,
          assets: [asset('1'), asset('2')],
          descriptions: [description()],
          more_items: 1,
          last_assetid: '2',
          total_inventory_count: 3,
        },
        {
          success: 1,
          assets: [asset('2')],
          descriptions: [description()],
          total_inventory_count: 3,
        },
      ],
    ],
    [
      'the same item twice on one page',
      [
        {
          success: 1,
          assets: [asset('1'), asset('1')],
          descriptions: [description()],
          total_inventory_count: 1,
        },
      ],
    ],
  ];

  it.each(cases)('%s', async (_name, pages) => {
    const { fetchImpl } = steamServing(pages as InventoryPage[]);
    const cache = new InMemoryInventoryCache();

    const result = await new InventoryService(
      new HttpInventoryFetcher({ fetchImpl }),
      cache,
    ).getInventory(STEAM_ID, { refresh: true });

    expect(result.visibility).toBe('UNAVAILABLE');
    expect(await cache.get(STEAM_ID)).toBeNull();
  });

  it('a last page without a total keeps the total of the page before it', async () => {
    const pages = [
      {
        success: 1,
        assets: [asset('1')],
        descriptions: [description()],
        more_items: 1,
        last_assetid: '1',
        total_inventory_count: 2,
      },
      { success: 1, assets: [asset('2')], descriptions: [description()] },
    ];
    const { fetchImpl } = steamServing(pages as InventoryPage[]);

    const result = await new InventoryService(
      new HttpInventoryFetcher({ fetchImpl }),
      new InMemoryInventoryCache(),
    ).getInventory(STEAM_ID);

    expect(result.visibility).toBe('PUBLIC');
  });
});

describe('the recorded real answers stay readable (T228)', () => {
  async function read(answer: object) {
    const { fetchImpl } = steamServing([answer as InventoryPage]);
    const result = await new InventoryService(
      new HttpInventoryFetcher({ fetchImpl }),
      new InMemoryInventoryCache(),
    ).getInventory(STEAM_ID);
    if (result.visibility !== 'PUBLIC') throw new Error(`not read: ${result.error.message}`);
    return result.inventory;
  }

  it('the empty CS2 inventory (200, total 0, no items — runbook §2, §9.2) is an empty inventory', async () => {
    expect(await read({ total_inventory_count: 0, success: 1, rwgrsn: -2 })).toEqual({
      items: [],
      totalCount: 0,
      tradeableCount: 0,
    });
  });

  it('the recorded one-item capture, byte for byte, is a complete inventory', async () => {
    const answer = JSON.parse(
      readFileSync(
        resolve(__dirname, '../../../Docs/INTEGRATION_RUNBOOKS/data/T122_owner_capture.json'),
        'utf8',
      ),
    ) as object;

    const inventory = await read(answer);

    expect(inventory.totalCount).toBe(1);
    expect(inventory.items[0].marketHashName).toBe('Tec-9 | Groundwater (Minimal Wear)');
  });
});
