import { logger as defaultLogger, type Logger } from '../logger.js';
import type {
  InventoryFetcher,
  InventoryFetchResult,
  RawInventoryItem,
} from './InventoryService.js';
import { withSteamRequestHeaders } from '../steamRequestHeaders.js';

/**
 * 08 §2.3 — Steam Community envanter okuma, doğrudan HTTP ile.
 *
 * NEDEN VAR (`UITour-InventoryClientRefusedBySteam` 🔴): `steamcommunity`
 * paketinin `getUserInventoryContents` çağrısı Steam'den **her denemede 429**
 * alıyordu; **aynı konteynerden, aynı dakikada**, birebir aynı URL + `Referer`
 * + `count=1000` ile düz `fetch` **her denemede 200** dönüyordu. Ölçümle elenen
 * hipotezler: User-Agent (paketin gönderdiği Chrome UA ile de 200) · URL biçimi
 * (`start_assetid` boş, sondaki eğik çizgi — üçü de 200) · profil gizliliği ·
 * `STEAM_API_KEY` (bu yol anahtar kullanmıyor). Geriye paketin taşıdığı eski
 * `request` HTTP yığını kaldı; bu adaptör onu devreden çıkardı. Paket T224'te
 * bağımlılıklardan da kaldırıldı; aşağıda "kütüphane" o paketi
 * (`steamcommunity@3.50.0`) anlatır.
 *
 * Kütüphanenin gözlenebilir davranışı **birebir** korunur, çünkü
 * `InventoryService` ona göre yazılmış:
 *   - sayfalama `more_items` / `last_assetid` üzerinden (08 §2.3),
 *   - `assets[] × descriptions[]` birleştirmesi `classid_instanceid` anahtarıyla,
 *     açıklamalar sayfalar arasında hatırlanarak (T228),
 *   - `asset_properties` assetid'ye göre eşlenir,
 *   - `total_inventory_count` **son sayfadan** taşınır (T125 kısa-okuma kapısı
 *     bunu ölçüyor),
 *   - gizli envanter tam olarak `'This profile is private.'` mesajıyla fırlatılır
 *     — `InventoryService.PRIVATE_INVENTORY_MARKER` bu dizgeye eşitlik arıyor,
 *   - hesabın CS2 envanteri hiç yoksa (ilk sayfada 401 + `null`) tam olarak
 *     {@link NO_INVENTORY_MESSAGE} fırlatılır — kütüphanede karşılığı yoktu,
 *     401 eskiden genel hataya düşüyordu (P2P-InventoryUnauthorizedMapping),
 *   - diğer HTTP hataları `'HTTP error {status}'` biçiminde fırlatılır, böylece
 *     loglar önceki uygulamayla karşılaştırılabilir kalır.
 *
 * Kendiyle çelişen cevap okunamadı sayılır (T228, ⚠ PARA): görülen eşyayla
 * birlikte "toplam 0" ve hiçbir sayfada açıklaması olmayan eşya. Kütüphane
 * ilkinde eşyaları atıyor, ikincisinde eşyayı adsız ve "takas edilemez"
 * veriyordu; backend ikisini de envanterin kendisi sanardı. Listenin tam
 * olduğunu göstermeyen cevap da okunamadıdır: toplam hiç gelmemişse, devam
 * sayfası bildirilip başlangıcı verilmemişse ya da aynı eşya iki kez geldiyse
 * (çift sayılan eşya eksik olanı örter).
 *
 * `getImageURL()` bilerek eklenir: `InventoryService.mapItem` bunu bir **metot**
 * olarak çağırıyor (`typeof raw.getImageURL === 'function' ? … : null`). Düz
 * JSON döndürseydik her item'ın görseli sessizce `null` olurdu — kütüphaneyi
 * değiştirirken en kolay kaçırılacak regresyon buydu.
 */

/** CS2 = appID 730, envanter context 2 (08 §2.3 yol parametreleri). */
const CS2_APP_ID = 730;
const CS2_CONTEXT_ID = 2;

/** Steam'in sayfa başına üst sınırı 5000; kütüphanenin kullandığı değer 1000. */
const PAGE_SIZE = 1000;

/**
 * Sonsuz döngü emniyeti. 1000'lik sayfalarla 50 sayfa = 50.000 item; bilinen en
 * büyük CS2 envanterlerinin çok üstünde. Aşılırsa bu bir Steam davranış
 * değişikliğidir ve sessizce yarım veri döndürmektense hata vermek doğrudur.
 */
const MAX_PAGES = 50;

/** 429 ve 5xx için sınırlı yeniden deneme (08 §2.6 — kuyruk bütçesini yakmadan). */
const RETRY_STATUSES = new Set([429, 500, 502, 503, 504]);
const MAX_ATTEMPTS = 3;
const BASE_BACKOFF_MS = 1_000;

export const PRIVATE_INVENTORY_MESSAGE = 'This profile is private.';

/**
 * Steam'in 401 + `null` cevabı: bu hesabın bu uygulama için HİÇ envanteri yok.
 *
 * Ölçüm (2026-10-02, anonim, 9 hesap): 401 envanterin **var olmadığını**
 * söyler ve gizlilikten önce gelir — envanteri gizli bir hesap, envanteri olan
 * bir oyunda (440/2) 403, hiç olmayan bir oyunda (570/2) 401 döndü; CS2
 * envanteri boş ama var olan bir hesap 200 + `total_inventory_count: 0`
 * döndü. Community profili kurulmamış hesapların 401'i de buradan gelir: CS2
 * envanterleri yoktur (753/6'ları 403 — gizli). Ayrıntı:
 * INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md §2.
 */
export const NO_INVENTORY_MESSAGE = 'This account has no inventory for this app.';

/** T228 — eşya görülmüşken ya da sayfalar sürerken gelen "toplam 0". */
const CONTRADICTORY_ZERO_MESSAGE =
  'Steam answered total_inventory_count 0 for an inventory that is not empty';

/** T228 — kısa okuma kapısı (T125) toplam olmadan hiçbir şey ölçemez. */
const MISSING_TOTAL_MESSAGE = 'Steam sent no total_inventory_count';

interface SteamAsset {
  assetid?: string;
  id?: string;
  classid?: string;
  instanceid?: string;
  amount?: string;
  contextid?: string;
  currencyid?: string;
}

interface SteamInventoryResponse {
  success?: number | boolean;
  assets?: SteamAsset[];
  descriptions?: SteamDescription[];
  asset_properties?: { assetid?: string; asset_properties?: unknown }[];
  total_inventory_count?: number;
  more_items?: number | boolean;
  last_assetid?: string;
  error?: string;
  Error?: string;
}

type SteamDescription = Record<string, unknown>;

/** Bir sayfada görülen eşya; açıklaması başka sayfada gelmiş olabilir. */
interface SeenAsset {
  asset: SteamAsset;
  descriptionKey: string;
  ownPageDescription: SteamDescription | undefined;
  properties: unknown;
}

export interface HttpInventoryFetcherOptions {
  /** Test edilebilirlik için enjekte edilebilir fetch yüzeyi. */
  fetchImpl?: typeof fetch;
  /** Yeniden denemeler arası bekleme — testler 0 geçer. */
  sleep?: (ms: number) => Promise<void>;
  log?: Logger;
}

const defaultSleep = (ms: number): Promise<void> => new Promise((r) => setTimeout(r, ms));

export class HttpInventoryFetcher implements InventoryFetcher {
  private readonly fetchImpl: typeof fetch;
  private readonly sleep: (ms: number) => Promise<void>;
  private readonly log: Logger;

  constructor(options: HttpInventoryFetcherOptions = {}) {
    this.fetchImpl = options.fetchImpl ?? fetch;
    this.sleep = options.sleep ?? defaultSleep;
    this.log = options.log ?? defaultLogger;
  }

  async fetch(steamId: string, language: string): Promise<InventoryFetchResult> {
    const seen: SeenAsset[] = [];
    const seenIds = new Set<string | undefined>();
    const allDescriptions = new Map<string, SteamDescription>();
    let totalInventoryCount: number | null = null;
    let startAssetId: string | undefined;

    for (let page = 0; page < MAX_PAGES; page++) {
      const body = await this.fetchPage(steamId, language, startAssetId);

      // Boş envanter — yalnız ilk sayfada, eşya ve devam sayfası yokken.
      if (body.success && body.total_inventory_count === 0) {
        const carriesItems = (body.assets ?? []).some((a) => a.currencyid == null);
        if (page > 0 || carriesItems || body.more_items) {
          throw new Error(CONTRADICTORY_ZERO_MESSAGE);
        }
        return { items: [], totalInventoryCount: 0 };
      }

      // CS2'ye özel: görünür item yokken `assets` hiç gelmez.
      if (body.success && !body.assets) {
        return completeRead(
          seen,
          allDescriptions,
          body.total_inventory_count ?? totalInventoryCount,
        );
      }

      if (!body.success || !body.assets || !body.descriptions) {
        throw new Error(body.error || body.Error || 'Malformed response');
      }

      const descriptions = indexDescriptions(body.descriptions);
      for (const [key, description] of descriptions) allDescriptions.set(key, description);
      const assetProperties = indexAssetProperties(body.asset_properties);

      for (const asset of body.assets) {
        // Para birimi girdileri envanter listesine girmez (kütüphane bunları
        // ayrı `currency` dizisine koyuyor ve çağıran taraf kullanmıyor).
        if (asset.currencyid != null) continue;
        const assetId = asset.assetid ?? asset.id;
        if (seenIds.has(assetId)) throw new Error(`Steam sent item ${assetId} twice`);
        seenIds.add(assetId);
        const descriptionKey = `${asset.classid}_${asset.instanceid || '0'}`;
        seen.push({
          asset,
          descriptionKey,
          ownPageDescription: descriptions.get(descriptionKey),
          properties: assetProperties.get(asset.assetid ?? asset.id ?? ''),
        });
      }

      // `total_inventory_count` son sayfadan taşınır — T125 kısa-okuma kapısının
      // ölçtüğü yardımcı ölçü budur.
      totalInventoryCount = body.total_inventory_count ?? totalInventoryCount;

      if (!body.more_items) return completeRead(seen, allDescriptions, totalInventoryCount);
      startAssetId = body.last_assetid;
      if (!startAssetId) throw new Error('Steam announced more items without last_assetid');
    }

    throw new Error(`Inventory pagination exceeded ${MAX_PAGES} pages`);
  }

  private async fetchPage(
    steamId: string,
    language: string,
    startAssetId: string | undefined,
  ): Promise<SteamInventoryResponse> {
    const url = new URL(
      `https://steamcommunity.com/inventory/${steamId}/${CS2_APP_ID}/${CS2_CONTEXT_ID}`,
    );
    url.searchParams.set('l', language);
    url.searchParams.set('count', String(PAGE_SIZE));
    if (startAssetId) url.searchParams.set('start_assetid', startAssetId);

    let lastStatus = 0;
    for (let attempt = 1; attempt <= MAX_ATTEMPTS; attempt++) {
      const response = await this.fetchImpl(url.toString(), {
        // T172q — Accept-Language: en-US (steamRequestHeaders.ts): without it
        // undici sends `*` and Steam answered 429 from the server IP.
        headers: withSteamRequestHeaders({
          Referer: `https://steamcommunity.com/profiles/${steamId}/inventory`,
          Accept: 'application/json, text/plain, */*',
        }),
      });

      if (response.ok) return (await response.json()) as SteamInventoryResponse;

      lastStatus = response.status;

      // 403 + gövde `null` = "envanter gizli". Steam bunun için ayrı bir kod
      // vermiyor; gövdeyi okumak tek ayırt edici sinyal (kütüphane de aynısını
      // yapıyordu). Yeniden denenmez — durum kalıcıdır.
      if (response.status === 403) {
        const text = (await response.text()).trim();
        if (text === 'null' || text === '') throw new Error(PRIVATE_INVENTORY_MESSAGE);
        throw new Error(`HTTP error ${response.status}`);
      }

      // 401 + gövde `null` = "bu hesabın CS2 envanteri yok" (NO_INVENTORY_MESSAGE).
      // Yalnız ilk sayfada: ilk sayfası okunmuş bir envanter vardır, sonraki
      // bir sayfanın 401'i bu anlama gelemez ve genel hataya düşer. Durum
      // kalıcıdır — yeniden denenmez.
      if (response.status === 401 && !startAssetId) {
        const text = (await response.text()).trim();
        if (text === 'null' || text === '') throw new Error(NO_INVENTORY_MESSAGE);
        throw new Error(`HTTP error ${response.status}`);
      }

      if (!RETRY_STATUSES.has(response.status) || attempt === MAX_ATTEMPTS) break;

      const waitMs = BASE_BACKOFF_MS * 2 ** (attempt - 1);
      this.log.warn(
        { steamId, status: response.status, attempt, waitMs },
        'Steam inventory request rejected — retrying',
      );
      await this.sleep(waitMs);
    }

    throw new Error(`HTTP error ${lastStatus}`);
  }
}

function completeRead(
  seen: SeenAsset[],
  allDescriptions: Map<string, SteamDescription>,
  totalInventoryCount: number | null,
): InventoryFetchResult {
  if (totalInventoryCount == null) throw new Error(MISSING_TOTAL_MESSAGE);
  return { items: mergeItems(seen, allDescriptions), totalInventoryCount };
}

/**
 * Görülen eşyaları açıklamalarıyla birleştirir: önce eşyanın kendi sayfası, yoksa
 * öteki sayfalar. Hiçbirinde yoksa okuma başarısızdır; eşyanın adı ve takas
 * durumu bilinmiyor.
 */
function mergeItems(
  seen: SeenAsset[],
  allDescriptions: Map<string, SteamDescription>,
): RawInventoryItem[] {
  return seen.map(({ asset, descriptionKey, ownPageDescription, properties }) => {
    const description = ownPageDescription ?? allDescriptions.get(descriptionKey);
    if (!description) {
      throw new Error(`Steam sent no description for item class ${descriptionKey}`);
    }
    return buildItem(asset, description, properties);
  });
}

/** `classid_instanceid` → description (kütüphanenin `getDescription` araması). */
function indexDescriptions(descriptions: SteamDescription[]): Map<string, SteamDescription> {
  const map = new Map<string, SteamDescription>();
  for (const d of descriptions) {
    const classId = String((d as { classid?: unknown }).classid ?? '');
    const instanceId = String((d as { instanceid?: unknown }).instanceid ?? '0') || '0';
    map.set(`${classId}_${instanceId}`, d);
  }
  return map;
}

function indexAssetProperties(
  entries: { assetid?: string; asset_properties?: unknown }[] | undefined,
): Map<string, unknown> {
  const map = new Map<string, unknown>();
  for (const entry of entries ?? []) {
    if (entry?.assetid != null) map.set(entry.assetid, entry.asset_properties);
  }
  return map;
}

/**
 * Kütüphanenin `CEconItem`'i ile aynı gözlenebilir şekli üretir: asset alanları, üstüne
 * ÇAKIŞMAYAN description alanları, normalize edilmiş id/instanceid ve boolean
 * bayraklar — artı `getImageURL()` metodu.
 */
function buildItem(
  asset: SteamAsset,
  description: SteamDescription,
  assetProperties: unknown,
): RawInventoryItem {
  const item: Record<string, unknown> = { ...asset };

  const id = asset.id ?? asset.assetid;
  item.assetid = id;
  item.id = id;
  item.instanceid = asset.instanceid || '0';
  item.contextid = asset.contextid ?? String(CS2_CONTEXT_ID);

  for (const [key, value] of Object.entries(description)) {
    // Kütüphanenin kuralı: asset'te ZATEN olan alan description'dan
    // ezilmez (`!this.hasOwnProperty(thing)`).
    if (!(key in item)) item[key] = value;
  }

  item.tradable = Boolean(item.tradable);
  item.marketable = Boolean(item.marketable);
  if (assetProperties != null) item.asset_properties = assetProperties;

  const iconUrl = item.icon_url;
  item.getImageURL = (): string | null =>
    typeof iconUrl === 'string' && iconUrl.length > 0
      ? `https://steamcommunity-a.akamaihd.net/economy/image/${iconUrl}/`
      : null;

  return item as unknown as RawInventoryItem;
}
