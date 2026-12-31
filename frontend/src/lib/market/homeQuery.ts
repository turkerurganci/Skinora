import { BlockchainNetwork } from "@/types/enums";
import {
  ITEM_EXTERIORS,
  MARKET_CATEGORIES,
  MARKET_PATHS,
  type ItemExterior,
  type MarketCategory,
} from "./catalog";

/**
 * T209 — S24's address: search, filters, order and page (04 §7.9, 07 §13.4 MK2).
 *
 * The address is written by anyone, so every value is checked here before a
 * request is made. A filter the page does not understand is a `problem`: no
 * product is asked for, because dropping it silently would show products the
 * visitor's filter excludes. An unknown order or page reads as the default, as
 * in the backend (07 §2.7).
 */

export const MARKET_SORTS = ["price", "price_desc", "newest"] as const;
export type MarketSort = (typeof MARKET_SORTS)[number];

/** The one step the panel offers for each seller measure (04 §7.9). */
export const TOP_RATED_SCORE = "4.5";
export const FAST_APPROVAL_MINUTES = "15";

const MARKET_NETWORKS: readonly string[] = Object.values(BlockchainNetwork);

/** Limits of the backend (`ProductListQuery`). */
export const SEARCH_LIMITS = { minLength: 2, maxLength: 100, maxWords: 10 } as const;
const MAX_WEAPON_LENGTH = 60;
const MAX_PRICE = 1_000_000_000;
const MAX_PAGE = 1_000_000;

export type RangeProblem = "order" | "number";
export interface MarketQueryProblems {
  search?: true;
  wear?: RangeProblem;
  price?: RangeProblem;
  /** A closed-list value or flag that is not on its list. */
  filter?: true;
}

export interface MarketHomeQuery {
  q: string | null;
  category: MarketCategory | null;
  /** Steam's own name; not a closed list (06 §3.31). */
  weapon: string | null;
  exteriors: ItemExterior[];
  wearMin: string | null;
  wearMax: string | null;
  priceMin: string | null;
  priceMax: string | null;
  topRated: boolean;
  fastApproval: boolean;
  statTrak: boolean;
  souvenir: boolean;
  network: string | null;
  sort: MarketSort;
  page: number;
  problems: MarketQueryProblems;
}

export const EMPTY_HOME_QUERY: Readonly<MarketHomeQuery> = {
  q: null,
  category: null,
  weapon: null,
  exteriors: [],
  wearMin: null,
  wearMax: null,
  priceMin: null,
  priceMax: null,
  topRated: false,
  fastApproval: false,
  statTrak: false,
  souvenir: false,
  network: null,
  sort: "price",
  page: 1,
  problems: {},
};

export type RangeKind = "wear" | "price";
const RANGE_LIMIT: Record<RangeKind, number> = { wear: 1, price: MAX_PRICE };

/** What is wrong with a range, or null. Empty ends are allowed. */
export function rangeProblem(
  kind: RangeKind,
  min: string | null,
  max: string | null,
): RangeProblem | null {
  const usable = (value: string | null) =>
    value === null || (/^\d{1,12}(\.\d{1,12})?$/.test(value) && Number(value) <= RANGE_LIMIT[kind]);
  if (!usable(min) || !usable(max)) return "number";
  return min !== null && max !== null && Number(min) > Number(max) ? "order" : null;
}

/** "33,75" and "1,240.50" as they are typed → "33.75", "1240.50"; empty → null. */
export function normalizeNumberInput(raw: string): string | null {
  const text = raw.replace(/\s/g, "");
  if (text === "") return null;
  if (/^[1-9]\d{0,2}(,\d{3})+(\.\d+)?$/.test(text)) return text.replaceAll(",", "");
  return text.replace(",", ".");
}

/** The words MK2 compares: the bar in Steam's names is not one. */
function isSearch(text: string): boolean {
  const words = new Set(text.split(/\s+/).filter((word) => word !== "" && word !== "|"));
  return (
    text.length >= SEARCH_LIMITS.minLength &&
    text.length <= SEARCH_LIMITS.maxLength &&
    words.size > 0 &&
    words.size <= SEARCH_LIMITS.maxWords
  );
}

export type RawParams = Record<string, string | string[] | undefined>;

export function parsePage(value: string | null | undefined): number {
  const page = /^\d{1,7}$/.test(value ?? "") ? Number(value) : 1;
  return page >= 1 && page <= MAX_PAGE ? page : 1;
}

/** First value of a parameter, trimmed; blank counts as absent. */
export function firstParam(params: RawParams, name: string): string | null {
  const value = params[name];
  return (Array.isArray(value) ? value[0] : value)?.trim() || null;
}

export function parseMarketHomeQuery(params: RawParams): MarketHomeQuery {
  const problems: MarketQueryProblems = {};
  const one = (name: string) => firstParam(params, name);
  const oneOf = <T extends string>(name: string, allowed: readonly T[]): T | null => {
    const raw = one(name);
    const known = allowed.find((value) => value === raw) ?? null;
    if (raw !== null && known === null) problems.filter = true;
    return known;
  };

  const q = one("q");
  if (q !== null && !isSearch(q)) problems.search = true;

  const rawWeapon = one("weapon");
  const weapon =
    rawWeapon !== null && rawWeapon.length <= MAX_WEAPON_LENGTH && !/\p{C}/u.test(rawWeapon)
      ? rawWeapon
      : null;
  if (weapon !== rawWeapon) problems.filter = true;

  const rawExteriors = one("exterior")?.split(",") ?? [];
  const exteriors = ITEM_EXTERIORS.filter((exterior) => rawExteriors.includes(exterior));
  if (rawExteriors.some((raw) => !ITEM_EXTERIORS.some((known) => known === raw))) {
    problems.filter = true;
  }

  const [wearMin, wearMax] = [one("wearMin"), one("wearMax")];
  const [priceMin, priceMax] = [one("priceMin"), one("priceMax")];
  const wear = rangeProblem("wear", wearMin, wearMax);
  const price = rangeProblem("price", priceMin, priceMax);
  if (wear) problems.wear = wear;
  if (price) problems.price = price;

  return {
    q,
    category: oneOf("category", MARKET_CATEGORIES),
    weapon,
    exteriors,
    wearMin,
    wearMax,
    priceMin,
    priceMax,
    topRated: oneOf("minReputation", [TOP_RATED_SCORE]) !== null,
    fastApproval: oneOf("maxApprovalMinutes", [FAST_APPROVAL_MINUTES]) !== null,
    statTrak: oneOf("statTrak", ["true"]) !== null,
    souvenir: oneOf("souvenir", ["true"]) !== null,
    network: oneOf("network", MARKET_NETWORKS),
    sort: MARKET_SORTS.find((sort) => sort === one("sort")) ?? "price",
    page: parsePage(one("page")),
    problems,
  };
}

export function hasProblems(query: MarketHomeQuery): boolean {
  return Object.keys(query.problems).length > 0;
}

/** Everything but order and page, without the parts that have a problem. */
function filterParams(query: MarketHomeQuery): URLSearchParams {
  const { problems } = query;
  const params = new URLSearchParams();
  const put = (name: string, value: string | null) => {
    if (value !== null) params.set(name, value);
  };
  if (!problems.search) put("q", query.q);
  put("category", query.category);
  put("weapon", query.weapon);
  put("exterior", query.exteriors.join(",") || null);
  if (!problems.wear) {
    put("wearMin", query.wearMin);
    put("wearMax", query.wearMax);
  }
  if (!problems.price) {
    put("priceMin", query.priceMin);
    put("priceMax", query.priceMax);
  }
  put("minReputation", query.topRated ? TOP_RATED_SCORE : null);
  put("maxApprovalMinutes", query.fastApproval ? FAST_APPROVAL_MINUTES : null);
  put("statTrak", query.statTrak ? "true" : null);
  put("souvenir", query.souvenir ? "true" : null);
  put("network", query.network);
  return params;
}

const withQuestionMark = (params: URLSearchParams) => {
  const text = params.toString();
  return text ? `?${text}` : "";
};

/** The query string MK2 is asked with. Never call it for a query with problems. */
export function productsQuery(query: MarketHomeQuery): string {
  const params = filterParams(query);
  if (query.sort === "price_desc") {
    params.set("sortBy", "price");
    params.set("sortOrder", "desc");
  } else if (query.sort === "newest") {
    params.set("sortBy", "publishedAt");
    params.set("sortOrder", "desc");
  }
  if (query.page > 1) params.set("page", String(query.page));
  return withQuestionMark(params);
}

/**
 * S24's own address for a query, without the locale. Always `/market`: at `/` a
 * signed-in user is sent to the dashboard, so that address cannot be shared.
 */
export function marketHomePath(query: MarketHomeQuery): string {
  const params = filterParams(query);
  if (query.sort !== "price") params.set("sort", query.sort);
  if (query.page > 1) params.set("page", String(query.page));
  return MARKET_PATHS.home + withQuestionMark(params);
}

/** A changed filter starts from the first page; a corrected one is checked again. */
export function withFilters(
  query: MarketHomeQuery,
  change: Partial<Omit<MarketHomeQuery, "problems" | "page" | "sort">>,
): MarketHomeQuery {
  const params = filterParams({ ...query, ...change, problems: keepProblems(query, change) });
  return { ...parseMarketHomeQuery(Object.fromEntries(params)), sort: query.sort };
}

function keepProblems(
  { problems }: MarketHomeQuery,
  change: Partial<MarketHomeQuery>,
): MarketQueryProblems {
  return {
    search: "q" in change ? undefined : problems.search,
    wear: "wearMin" in change ? undefined : problems.wear,
    price: "priceMin" in change ? undefined : problems.price,
  };
}

export type ActiveFilter =
  | { kind: "q" | "category" | "weapon" | "network"; value: string }
  | { kind: "exterior"; value: ItemExterior }
  | { kind: "wear" | "price"; min: string | null; max: string | null }
  | { kind: "topRated" | "fastApproval" | "statTrak" | "souvenir" };

/** What the list is narrowed by, in the panel's order. */
export function activeFilters(query: MarketHomeQuery): ActiveFilter[] {
  const result: ActiveFilter[] = [];
  if (query.q !== null && !query.problems.search) result.push({ kind: "q", value: query.q });
  if (query.category) result.push({ kind: "category", value: query.category });
  if (query.weapon) result.push({ kind: "weapon", value: query.weapon });
  for (const value of query.exteriors) result.push({ kind: "exterior", value });
  for (const kind of ["wear", "price"] as const) {
    const [min, max] = [query[`${kind}Min`], query[`${kind}Max`]];
    if (!query.problems[kind] && (min !== null || max !== null)) result.push({ kind, min, max });
  }
  for (const kind of ["topRated", "fastApproval", "statTrak", "souvenir"] as const) {
    if (query[kind]) result.push({ kind });
  }
  if (query.network) result.push({ kind: "network", value: query.network });
  return result;
}

export function withoutFilter(query: MarketHomeQuery, filter: ActiveFilter): MarketHomeQuery {
  switch (filter.kind) {
    case "q":
      return withFilters(query, { q: null });
    case "category":
      return withFilters(query, { category: null });
    case "weapon":
      return withFilters(query, { weapon: null });
    case "network":
      return withFilters(query, { network: null });
    case "exterior":
      return withFilters(query, { exteriors: query.exteriors.filter((e) => e !== filter.value) });
    case "wear":
      return withFilters(query, { wearMin: null, wearMax: null });
    case "price":
      return withFilters(query, { priceMin: null, priceMax: null });
    default:
      return withFilters(query, { [filter.kind]: false });
  }
}

/** The panel's "Temizle": search, category and order are not in the panel and stay. */
export function withoutPanelFilters(query: MarketHomeQuery): MarketHomeQuery {
  return {
    ...EMPTY_HOME_QUERY,
    ...(query.problems.search ? {} : { q: query.q }),
    category: query.category,
    sort: query.sort,
  };
}
